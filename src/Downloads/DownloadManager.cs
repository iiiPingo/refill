using System;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // What Add() is asked to fetch. Url can be a web link, a magnet, a .torrent link or file, or a page with pictures.
    class DlRequest
    {
        public string Url = "", Name = "", Dir = "", Referer = "", Cookie = "", Agent = "", Source = "";
        public string Mode = "auto";       // auto | file | gallery | video (yt-dlp) | torrent (on this PC, no debrid)
        public string Title = "";          // a gallery's name (the browser sends the tab's title)
        public List<string> Images = new List<string>();   // a gallery's picture links, when the browser already found them
        public bool Paused;
        public bool NoSort;                // the Quick Download window's "Sort it when done" switched off
        public long SizeHint = -1;         // the size the browser already knows (for the Quick Download window)
        public bool Temp;                  // the Quick Download window's "Temporary": Clean up suggests it after a few days
        public bool Named;                 // he saw (or typed) the name in the Quick Download window: it's used as is
        public string UnzipPick = "";      // the small window's "Unzip when done": yes | no | "" (Settings decides)
        public string ConvertTo = "";      // "Download and convert to...": the target the converter makes once it finishes ("" = none)
        public string Batch = "";          // links added together: they share one popup when they have all ended
        public string Quality = "";        // Mode video: best | 1080 | 720 | 480 | mp3
        public int Index;                  // Mode video: which item of a post or playlist (1-based), 0 = the link itself
        public bool NoPrograms;            // asked for by Claude: a program is never saved
        public bool Ask;                   // it starts now and its folder is picked in the small window (To, when it is known already)
        public string To = "";
    }

    class DlResult
    {
        public DlItem Item;
        public string Error, Note;
        public bool Duplicate;
        public static DlResult Fail(string e) => new DlResult { Error = e };
    }

    // The download queue. Every Refill process (window, watcher, browser hand-off, Claude hook-up) uses these static
    // methods; DlStore keeps them from stepping on each other and aria2 does the transfers.
    static partial class Downloads
    {
        // unpack this one when it finishes? The small window's answer first, else Settings (Ask with no answer = no)
        public static bool WantsUnzip(Settings st, DlItem it) => it.UnzipPick == "yes" || it.UnzipPick != "no" && st.DlUnzipMode == "always";

        public static bool IsMagnet(string s) => (s ?? "").Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        // a magnet, a web link to a .torrent, or a full path to one. Never anything else: it ends up on qBittorrent's command line
        public static bool IsTorrent(string s)
        {
            if (IsMagnet(s)) return true;
            if (!DebridClient.IsTorrentFile(StripQuery(s))) return false;
            if (IsWebLink(s)) return true;
            string p = (s ?? "").Trim().Trim('"');
            try { return !p.StartsWith("-") && Path.IsPathRooted(p); } catch (ArgumentException) { return false; }
        }
        public static bool IsWebLink(string s) => Uri.TryCreate((s ?? "").Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "ftp" || u.Scheme == "sftp");
        static string StripQuery(string s) { s = (s ?? "").Trim(); int q = s.IndexOfAny(new[] { '?', '#' }); return q > 0 && !IsMagnet(s) ? s.Substring(0, q) : s; }

        // every link in pasted text (one per line, or spread through a paragraph)
        public static List<string> LinksIn(string text)
        {
            var found = new List<string>();
            foreach (Match m in Regex.Matches(text ?? "", @"magnet:\?[^\s""'<>]+|(?:https?|ftp)://[^\s""'<>]+", RegexOptions.IgnoreCase))
            {
                string v = m.Value.TrimEnd('.', ',', ')', ']', ';');
                if (!found.Contains(v)) found.Add(v);
            }
            // a local .torrent file path pasted or dropped
            foreach (var line in (text ?? "").Split('\n').Select(l => l.Trim().Trim('"')))
                if (line.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(line) && File.Exists(line) && !found.Contains(line)) found.Add(line);
            return found;
        }

        static readonly HashSet<string> PageExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "", ".html", ".htm", ".php", ".asp", ".aspx", ".jsp", ".shtml", ".cfm" };

        // a link that is most likely a web page (no file name at the end), not a file
        public static bool LooksLikePage(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
            string last = u.AbsolutePath.TrimEnd('/');
            last = last.Substring(last.LastIndexOf('/') + 1);
            return PageExt.Contains(Path.GetExtension(last));
        }

        // ------------------------------------------------------------ adding
        public static DlResult Add(Settings st, DlRequest r)
        {
            string url = (r.Url ?? "").Trim().Trim('"');
            if (url.Length == 0) return DlResult.Fail("No link.");
            // a file on another computer (\\server\share\x.torrent): opening it would send the user's Windows sign-in to that computer
            if (url.StartsWith("\\\\") || url.StartsWith("//")) return DlResult.Fail("Torrent files on network shares aren't opened. Copy it to this PC first.");
            bool torrent = IsTorrent(url);
            // a tracker's "download.php?id=5" that the browser knows is called x.torrent
            if (!torrent && IsWebLink(url) && r.Mode != "file" && r.Mode != "video" && r.Mode != "gallery" && DebridClient.IsTorrentFile(r.Name)) { torrent = true; r.Name = ""; r.Named = false; }
            if (!torrent && !IsWebLink(url)) return DlResult.Fail("That isn't a link Refill can download.");
            if (url.StartsWith("ftp", StringComparison.OrdinalIgnoreCase) && r.Mode == "gallery") r.Mode = "file";

            if (r.NoPrograms && (ClaudeGuard.IsProgram(CleanName(r.Name)) || ClaudeGuard.IsProgramLink(url))) return DlResult.Fail(ClaudeGuard.NoProgramsText);

            var it = new DlItem
            {
                Id = DlItem.NewId(), Url = url, Name = r.Named || r.Mode == "gallery" || IsTorrent(url) ? CleanName(r.Name) : NameTidy.Tidy(st, CleanName(r.Name), NameTidy.SiteOf(r), DateTime.Now), Dir = string.IsNullOrWhiteSpace(r.Dir) ? st.DownloadDir : r.Dir.Trim(),
                Referer = OneLine(r.Referer), Cookie = OneLine(r.Cookie), Agent = OneLine(r.Agent), Source = r.Source ?? "", Added = DateTime.UtcNow,
                NoSort = r.NoSort, Temp = r.Temp, UnzipPick = r.UnzipPick ?? "", ConvertTo = r.ConvertTo ?? "", Batch = r.Batch ?? "",
                NoPrograms = r.NoPrograms,
            };

            // already in the list and not finished: say so instead of fetching it twice
            // (a magnet counts by its torrent's hash: the same torrent with other trackers or another name is still the same download)
            string hash = TorrentHash(url);
            var dup = r.Mode == "video" ? null : DlStore.Load().FirstOrDefault(x => x.Unfinished && (string.Equals(x.Url, url, StringComparison.Ordinal) || string.Equals(x.Link, url, StringComparison.Ordinal)
                || hash.Length > 0 && (TorrentHash(x.Url) == hash || TorrentHash(x.Link) == hash)));
            if (dup != null) return new DlResult { Item = dup, Duplicate = true, Note = "Already downloading." };

            // a video from a page: yt-dlp downloads it (the watcher runs it, one or two at a time), then it joins the list like any file
            if (r.Mode == "video")
            {
                if (!IsWebLink(url) || torrent) return DlResult.Fail("That isn't a video page Refill can read.");
                var vdup = DlStore.Load().FirstOrDefault(x => x.Kind == "video" && x.Unfinished && string.Equals(x.Url, url, StringComparison.Ordinal) && x.Index == r.Index && x.Quality == VideoQ.Norm(r.Quality));
                if (vdup != null) return new DlResult { Item = vdup, Duplicate = true, Note = "Already downloading." };
                it.Kind = "video"; it.State = "waiting"; it.Quality = VideoQ.Norm(r.Quality); it.Index = Math.Max(0, r.Index);
                it.Name = VideoGrab.SafeName(r.Title.Length > 0 ? r.Title : r.Name);
                it.Source = r.Source.Length > 0 ? r.Source : HostOf(url);
                Put(it);
                return new DlResult { Item = it, Note = "Getting the video." };
            }
            if (r.Mode == "gallery")
            {
                it.Kind = "gallery"; it.State = "job"; it.Job = "find"; it.Source = r.Source.Length > 0 ? r.Source : "Gallery";
                it.Name = CleanName(r.Title).Length > 0 ? CleanName(r.Title) : HostOf(url);
                it.Extra = (r.Images ?? new List<string>()).Where(IsWebLink).Distinct().Take(2000).ToList();
                it.Dir = string.IsNullOrWhiteSpace(r.Dir) ? st.GalleryDir : r.Dir.Trim();
                Put(it);
                return new DlResult { Item = it, Note = "Looking for pictures." };
            }

            // a .torrent link (nyaa and other trackers): fetch the file first, so it gets its real name and the debrid service is sent
            // the file itself (it took a bare link for a broken magnet). A torrent file on this PC is copied, since the sorter may move it.
            if (torrent && !IsMagnet(url) && r.Mode != "gallery")
            {
                if (IsWebLink(url))
                {
                    string got = TorrentGet.Fetch(url, it.Id, it.Cookie, it.Referer, it.Agent, out string why);
                    if (got != null) { it.Link = url; it.Url = got; url = got; }
                    else if (TorrentRoute(st, r.Mode, r.NoPrograms) == "debrid") return DlResult.Fail(why);   // aria2 and qBittorrent can still try the link themselves
                }
                else if (File.Exists(url) && !Paths.Same(Path.GetDirectoryName(Path.GetFullPath(url)), TorrentGet.Folder))
                {
                    try { Directory.CreateDirectory(TorrentGet.Folder); string copy = Path.Combine(TorrentGet.Folder, it.Id + ".torrent"); File.Copy(url, copy, true); it.Link = url; it.Url = copy; url = copy; }
                    catch (Exception ex) { Log.Write("couldn't keep a copy of " + url + ": " + ex.Message); }
                }
                if (it.Name.Length == 0 && File.Exists(url)) it.Name = TorrentGet.NameOfFile(url);
                if (r.NoPrograms && File.Exists(url) && TorrentGet.FilesIn(url).Any(ClaudeGuard.IsProgram)) return DlResult.Fail(ClaudeGuard.NoProgramsText);
            }

            // torrents and magnets: Refill itself (the debrid service when one is set up, else aria2), or qBittorrent when picked and installed
            if (torrent && TorrentRoute(st, r.Mode, r.NoPrograms) == "qbit")
            {
                it.Kind = "qbit"; it.Source = "qBittorrent"; it.Torrent = true;
                if (it.Name.Length == 0) it.Name = MagnetName(url);
                string dir = string.IsNullOrWhiteSpace(r.Dir) && string.IsNullOrWhiteSpace(st.DlFolder) ? "" : it.Dir;   // else qBittorrent's own folder
                string why = QBittorrent.Send(url, dir, st.DlPick && !r.Paused);
                if (why != null) return DlResult.Fail(why);
                it.State = "done"; it.Told = "done"; it.Finished = DateTime.UtcNow; it.Dir = dir;
                Put(it);
                return new DlResult { Item = it, Note = "Sent to qBittorrent." };
            }

            if (torrent && TorrentRoute(st, r.Mode, r.NoPrograms) == "debrid")
            {
                // its size is in the .torrent file or the magnet's xl=: over the limit never goes to the service at all
                long known = File.Exists(url) ? TorrentGet.SizeOfFile(url) : TorrentGet.SizeOfMagnet(url);
                if (OverLimit(st, known))
                {

                    it.Note = OverNote(st, true);
                }
                else
                {
                    it.Kind = "debrid"; it.State = "job"; it.Job = "add"; it.Torrent = true; it.Source = DebridClient.ProviderDisplayName(st.Debrid);
                    if (it.Name.Length == 0) it.Name = MagnetName(url);
                    Put(it);
                    return new DlResult { Item = it, Note = "Sent to " + it.Source + "." };
                }
            }
            if (!torrent && st.HasDebrid && st.DlHosters && r.Mode != "file" && DebridClient.IsHoster(url, st.Debrid))
            {
                it.Kind = "debrid"; it.State = "job"; it.Job = "unrestrict"; it.Source = DebridClient.ProviderDisplayName(st.Debrid);
                if (it.Name.Length == 0) it.Name = NameFromUrl(url);
                Put(it);
                return new DlResult { Item = it, Note = "Getting it through " + it.Source + "." };
            }

            if (torrent) { it.Kind = "torrent"; it.Pick = st.DlPick && !r.Paused; if (it.Name.Length == 0) it.Name = MagnetName(url); }
            string err = (EnsureAriaHook ?? Aria2.EnsureRunning)(st);
            if (err != null) return DlResult.Fail(err);
            if (r.Ask && !torrent)
            {
                string own = Path.Combine(Incoming.Root(st.DownloadDir), it.Id);
                it.Hold = true; it.To = r.To; it.Asker = Here; it.TidyName = !r.Named && it.Name.Length == 0;
                it.Dir = Incoming.Ready(own) ? own : st.DownloadDir;
            }
            try { it.Gid = (AriaAddHook ?? AriaAdd)(it, r.Paused); }
            catch (Exception ex) { return DlResult.Fail("aria2 couldn't take it: " + ex.Message); }
            it.State = r.Paused ? "paused" : "waiting";
            if (it.Name.Length == 0) it.Name = NameFromUrl(url);
            // without its row nobody would see it: it doesn't stay in aria2 either
            try { Put(it); }
            catch (Exception ex) { TryAria("aria2.forceRemove", it.Gid); Log.Write("couldn't add to the downloads list: " + ex.Message); return DlResult.Fail(ex.Message); }
            Aria2.SaveSoon();
            return new DlResult { Item = it };
        }

        // who gets a torrent or magnet: "qbit" (only when picked in Settings), "debrid" or "aria2". The Quick Download window's "on this PC" (Mode torrent) never picks the debrid service.
        // One Claude asked for stays with Refill (noPrograms): it can't look at what qBittorrent saves.
        public static string TorrentRoute(Settings st, string mode, bool noPrograms = false)
        {
            if (!noPrograms && st.DlTorrents == "qbittorrent" && QBittorrent.Find() != null) return "qbit";   // opt-in; not installed: Refill keeps it
            return st.HasDebrid && st.DlDebridTorrents && mode != "torrent" ? "debrid" : "aria2";
        }

        // tests: aria2 and the clock stand-ins (never his real aria2 or waiting minutes)
        internal static Func<Settings, string> EnsureAriaHook;
        internal static Func<DlItem, bool, string> AriaAddHook;
        internal static Func<DateTime> ClockHook;
        static DateTime Now() => ClockHook != null ? ClockHook() : DateTime.UtcNow;

        // the size limit for TorBox / Real-Debrid: 0 = none, an unknown size (0) is never "over"
        public static bool OverLimit(Settings st, long size) => st.DebridMaxBytes > 0 && size > st.DebridMaxBytes;

        static string OverNote(Settings st, bool torrent) =>
            "Over your " + DebridClient.ProviderDisplayName(st.Debrid) + " size limit, downloading it " + (torrent ? "over P2P" : "directly");

        static void Put(DlItem it) => DlStore.Update(l => { l.Add(it); return true; });

        // the browser's own name ("Chrome", "Edge", "Brave"): what the extension says, else read from its user agent
        public static string BrowserName(string said, string agent)
        {
            said = CleanName(said ?? "");
            if (said.Length > 0 && said.Length <= 20) return said;
            string a = agent ?? "";
            if (a.Contains("Edg/") || a.Contains("Edge/")) return "Edge";
            if (a.Contains("OPR/")) return "Opera";
            if (a.Contains("Vivaldi/")) return "Vivaldi";
            if (a.Contains("Firefox/")) return "Firefox";
            if (a.Contains("Chrome/")) return "Chrome";
            return "Browser";
        }

        static readonly HashSet<string> SecondLevel = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "co", "com", "ac", "gov", "edu", "org", "net", "ne", "or", "go", "sch", "mil", "nic" };

        // a site as people say it: files.prod.blackboard.com -> blackboard.com, news.bbc.co.uk -> bbc.co.uk
        public static string SiteName(string url)
        {
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) || u.Host.Length == 0) return "";
            string h = u.Host.ToLowerInvariant();
            if (u.HostNameType != UriHostNameType.Dns) return h;   // an IP address stays as it is
            var parts = h.Split('.').Where(x => x.Length > 0).ToArray();
            if (parts.Length <= 2) return h.StartsWith("www.") ? h.Substring(4) : h;
            int keep = parts[parts.Length - 1].Length == 2 && SecondLevel.Contains(parts[parts.Length - 2]) ? 3 : 2;
            return string.Join(".", parts.Skip(Math.Max(0, parts.Length - keep)));
        }

        // header values for aria2: a line break would start a header (or a session option) of its own
        internal static string OneLine(string v) => (v ?? "").Replace("\r", "").Replace("\n", "").Trim();

        public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "Gallery";

        // Windows' own list, written out so it's the same everywhere (Path.GetInvalidFileNameChars differs by system)
        static readonly char[] BadNameChars = "<>:\"/\\|?*".ToCharArray().Concat(Enumerable.Range(0, 32).Select(i => (char)i)).ToArray();

        // names Windows keeps for itself, with any ending: a file can't be called that
        internal static readonly Regex Reserved = new Regex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\s*(\.|$)", RegexOptions.IgnoreCase);
        public static string CleanName(string n)
        {
            n = (n ?? "").Trim();
            foreach (char c in BadNameChars) n = n.Replace(c, ' ');
            n = Regex.Replace(n, @"\s+", " ").Trim().TrimEnd('.');
            if (Reserved.IsMatch(n)) n = "_" + n;
            if (n.Length <= 150) return n;
            // too long: shorten the name, keep the file ending
            string ext = Path.GetExtension(n);
            if (ext.Length < 2 || ext.Length > 12 || ext.Contains(" ")) ext = "";
            return (n.Substring(0, 150 - ext.Length).Trim().TrimEnd('.') + ext).Trim();
        }

        public static string NameFromUrl(string url)
        {
            try
            {
                var u = new Uri(url);
                string last = Uri.UnescapeDataString(u.AbsolutePath.TrimEnd('/'));
                last = last.Substring(last.LastIndexOf('/') + 1);
                return CleanName(last.Length > 0 ? last : u.Host);
            }
            catch { return ""; }
        }

        // a magnet's torrent hash as 40 lower-case hex digits (the 32-letter base32 form is turned into hex), "" when it has none
        public static string TorrentHash(string url)
        {
            if (!IsMagnet(url ?? "")) return "";
            var m = Regex.Match(url, @"xt=urn:btih:([0-9a-fA-F]{40}|[A-Za-z2-7]{32})(?![0-9A-Za-z])", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            string h = m.Groups[1].Value;
            if (h.Length == 40) return h.ToLowerInvariant();
            var sb = new StringBuilder(40);
            int buffer = 0, bits = 0;
            foreach (char ch in h.ToUpperInvariant())
            {
                int v = ch >= 'A' && ch <= 'Z' ? ch - 'A' : ch - '2' + 26;
                buffer = (buffer << 5) | v; bits += 5;
                if (bits >= 8) { bits -= 8; sb.Append(((buffer >> bits) & 0xFF).ToString("x2")); }
            }
            return sb.ToString();
        }

        public static string MagnetName(string url)
        {
            if (!IsMagnet(url)) return CleanName(Path.GetFileNameWithoutExtension(StripQuery(url)));
            var m = Regex.Match(url, @"[?&]dn=([^&]+)", RegexOptions.IgnoreCase);
            return m.Success ? CleanName(Uri.UnescapeDataString(m.Groups[1].Value.Replace('+', ' '))) : "Torrent";
        }

        static string AriaAdd(DlItem it, bool paused) => AriaAdd(it, paused, null, null);

        // hands one item to aria2 with its folder, name and the browser's headers; returns aria2's id.
        // at: SiteCookies.ForAria's answer when the caller already asked (outside the list's lock)
        static string AriaAdd(DlItem it, bool paused, (string url, string cookie)? at, HashSet<string> stayed)
        {
            var (url, cookie) = at ?? CookieTarget(it, stayed);
            var opt = new Dictionary<string, object> { ["dir"] = it.Dir };
            if (it.Kind == "file" && it.Name.Length > 0 && Path.HasExtension(it.Name)) opt["out"] = it.Name;
            if (it.Kind == "file") opt["follow-torrent"] = "false";   // a .torrent that turns up is handled below, by the torrent settings
            var headers = new List<string>();
            if (cookie.Length > 0) headers.Add("Cookie: " + OneLine(cookie));
            if (headers.Count > 0) opt["header"] = headers;
            if (it.Referer.Length > 0) opt["referer"] = OneLine(it.Referer);
            if (it.Agent.Length > 0) opt["user-agent"] = OneLine(it.Agent);
            if (it.LimitKB > 0) opt["max-download-limit"] = Aria2.Limit(it.LimitKB);
            if (it.Kind == "torrent" && !it.Pick && it.PickFiles.Length > 0) opt["select-file"] = it.PickFiles;   // the files he picked, also after a retry
            // a Low one waits for its turn (Priority.cs lets it go, at the next look when nothing else is there)
            it.Held = !paused && !it.Pick && it.Priority < 0 && it.Next == 0;
            if (paused || it.Held) opt["pause"] = "true";
            if (it.Kind == "torrent" && it.Pick)
            {
                // wait for the file list before anything downloads: a magnet's real download (after its details arrive) starts paused,
                // a .torrent file starts paused straight away
                if (File.Exists(it.Url)) opt["pause"] = "true"; else opt["pause-metadata"] = "true";
            }
            if (it.Hold && Incoming.Holds(it.Dir)) Incoming.Ready(it.Dir);
            try { Directory.CreateDirectory(it.Dir); } catch (Exception hid) { Log.Hidden(hid); }
            if (it.Kind == "torrent" && File.Exists(it.Url))
                return (string)Aria2.Call("aria2.addTorrent", Convert.ToBase64String(File.ReadAllBytes(it.Url)), new List<object>(), opt);
            return (string)Aria2.Call("aria2.addUri", new List<object> { url }, opt);
        }

        // a torrent never carries cookies (aria2 would send them to every tracker in it); Refill fetched the .torrent file itself
        internal static (string url, string cookie) CookieTarget(DlItem it, HashSet<string> stayed = null) =>
            it.Kind == "torrent" ? (it.Url, "") : SiteCookies.ForAria(it.Url, it.Cookie, OneLine(it.Referer), OneLine(it.Agent), stayed);

        // ------------------------------------------------------------ keeping the list in step with aria2
        internal static int Page = 1000;
        static readonly string[] Keys = { "gid", "status", "totalLength", "completedLength", "downloadSpeed", "errorCode", "errorMessage", "files", "followedBy", "following", "bittorrent", "numSeeders", "connections", "dir" };

        // reads aria2's live state into the list. ensure: start aria2 when downloads are waiting and it isn't running.
        // Returns the whole list (with speeds); finished = what turned done during this call.
        public static List<DlItem> Refresh(Settings st, bool ensure, out List<DlItem> finished, out string problem)
        {
            var done = new List<DlItem>();
            string prob = null;
            // talk to aria2 first, outside the list's lock: starting it or a slow answer must never hold up the browser,
            // the window or Claude while they add or change a download
            var snap = DlStore.Load();
            var known = new HashSet<string>(snap.Where(i => i.InAria).Select(i => i.Id + "|" + i.Gid));
            var all = new Dictionary<string, Dictionary<string, object>>();
            var queue = new List<string>();   // aria2's line, in its order
            // nothing in the list for aria2: only now and then a look for one without a row
            bool lookAnyway = ensure && DateTime.UtcNow - strayLook > (StrayTime < TimeSpan.FromSeconds(30) ? StrayTime : TimeSpan.FromSeconds(30));
            if (known.Count == 0 && !(lookAnyway && Aria2.Ping())) { finished = done; problem = null; return snap; }
            strayLook = DateTime.UtcNow;
            if (!Aria2.Ping())
            {
                if (!ensure || !snap.Any(i => i.InAria && i.State != "paused")) { finished = done; problem = Aria2.Installed ? null : "aria2 isn't installed"; return snap; }
                prob = Aria2.EnsureRunning(st);
                if (prob != null) { finished = done; problem = prob; return snap; }
            }
            try
            {
                int Take(object answer)
                {
                    var got = (answer as List<object>)?.OfType<Dictionary<string, object>>().ToList() ?? new List<Dictionary<string, object>>();
                    foreach (var o in got) all[MiniJson.Str(o, "gid") ?? ""] = o;
                    return got.Count;
                }
                Take(Aria2.Call("aria2.tellActive", new object[] { Keys }));
                // a page at a time: a long queue doesn't fit in one answer
                foreach (var which in new[] { "aria2.tellWaiting", "aria2.tellStopped" })
                    for (int from = 0; from < 200 * Page; from += Page)
                    {
                        var got = Aria2.Call(which, new object[] { from, Page, Keys });
                        if (which == "aria2.tellWaiting" && got is List<object> some) queue.AddRange(some.OfType<Dictionary<string, object>>().Select(o => MiniJson.Str(o, "gid") ?? ""));
                        if (Take(got) < Page) break;
                    }
            }
            catch (Exception ex) { finished = done; problem = "aria2 didn't answer: " + ex.Message; return snap; }

            // one that wasn't in those lists may have moved up while they were read: ask about it by itself before calling it lost
            var lost = new HashSet<string>();
            int asked = 0;
            foreach (var it in snap.Where(i => i.InAria && !all.ContainsKey(i.Gid)))
            {
                if (++asked > 200) break;   // the rest are looked at next time
                try { if (Aria2.Call("aria2.tellStatus", it.Gid, Keys) is Dictionary<string, object> o) all[it.Gid] = o; }
                catch (Aria2.RpcException) { lost.Add(it.Gid); }
                catch (Exception hid) { Log.Hidden(hid); break; }   // no answer: not known either way, and no use waiting as long again for each of the others
            }
            // a failed connection while this PC is offline says nothing about the download
            bool offline = all.Values.Any(o => MiniJson.Str(o, "status") == "error" && Dropped(MiniJson.Str(o, "errorCode"), MiniJson.Str(o, "errorMessage"))) && !(OnlineHook ?? Online)();

            // torrents' files get the "from the internet" mark before any of them shows as finished
            MarkTorrents(all, snap);

            var list = DlStore.Update<List<DlItem>>(items =>
            {
                bool changed = false;
                var mine = items.Where(i => i.InAria).ToList();
                if (mine.Count == 0) { Strays(all, items); return (false, items); }

                foreach (var it in mine)
                {
                    // a magnet's first id only fetches the torrent's details; the real download follows under a new id
                    for (int hop = 0; hop < 3 && all.TryGetValue(it.Gid, out var f0) && MiniJson.Str(f0, "status") == "complete"; hop++)
                    {
                        var next = MiniJson.Arr(f0, "followedBy")?.OfType<string>().FirstOrDefault();
                        if (next == null) break;
                        TryAria("aria2.removeDownloadResult", it.Gid);
                        it.Gid = next; it.Kind = "torrent"; changed = true;
                    }
                    if (!all.TryGetValue(it.Gid, out var o))
                    {
                        // added (or moved to a new id) after aria2 was asked: the next look sees it
                        if (!known.Contains(it.Id + "|" + it.Gid) || !lost.Contains(it.Gid)) continue;
                        // aria2 doesn't know it (its session was lost): a file that is all there is done, else it can be retried
                        if (LooksFinished(it)) { it.State = "done"; it.Finished = DateTime.UtcNow; Landed(it); if (!ClaudeGuard.Block(it)) { if (it.Hold) it.State = "place"; else done.Add(it); } }
                        // it was added just before a crash or a power cut: starts again by itself, once
                        else if (it.Tries == 0 && !it.Pick) { it.State = "paused"; it.Gid = ""; it.Speed = 0; it.Tries = 1; it.TriedAt = it.Have; it.StartAt = DateTime.UtcNow; }
                        else { it.State = "error"; it.Error = "aria2 lost track of it. Retry starts it again."; it.Gid = ""; }
                        changed = true;
                        continue;
                    }
                    string status = MiniJson.Str(o, "status") ?? "";
                    it.Size = ParseL(MiniJson.Str(o, "totalLength"));
                    it.Have = ParseL(MiniJson.Str(o, "completedLength"));
                    it.Speed = ParseL(MiniJson.Str(o, "downloadSpeed"));
                    it.Peers = (int)ParseL(MiniJson.Str(o, "numSeeders") ?? MiniJson.Str(o, "connections"));
                    var files = MiniJson.Arr(o, "files")?.OfType<Dictionary<string, object>>().ToList() ?? new List<Dictionary<string, object>>();
                    string btName = MiniJson.Str(MiniJson.Obj(MiniJson.Obj(o, "bittorrent"), "info"), "name");
                    string first = files.Select(f => MiniJson.Str(f, "path")).FirstOrDefault(p => !string.IsNullOrEmpty(p));
                    string where = MiniJson.Str(o, "dir") ?? it.Dir;
                    string path = TopPath(where, btName, first);
                    if (path.Length > 0 && path != it.Path && !path.StartsWith("[METADATA]")) { it.Path = path; changed = true; }
                    string nm = !string.IsNullOrEmpty(btName) ? btName : first != null && !first.StartsWith("[METADATA]") ? Path.GetFileName(first) : "";
                    if (it.As.Length > 0) nm = it.As;
                    if (nm.Length > 0 && nm != it.Name) { it.Name = nm; changed = true; }
                    string state = status == "complete" ? "done" : status == "error" ? "error" : status == "removed" ? "error" : status;
                    if (it.Held && state == "paused" && it.State == "waiting") state = "waiting";   // paused by Refill until its turn
                    if (state != it.State)
                    {
                        it.State = state; changed = true;
                        if (state == "done" && it.Kind == "file" && IsWebPageInstead(it.Path))
                        {
                            TryAria("aria2.removeDownloadResult", it.Gid);
                            ToBin(it.Path);   // never for good: if this guess is wrong, the file is in the bin
                            it.State = "error"; it.Error = "The site sent a web page instead of the file. Download it in the browser, or paste a fresh link."; it.Speed = 0;
                            continue;
                        }
                        if (state == "done")
                        {
                            TryAria("aria2.removeDownloadResult", it.Gid);
                            it.Finished = DateTime.UtcNow; it.Have = it.Size; Landed(it);
                            it.Cookie = "";   // the site's sign-in isn't needed any more, so it isn't kept on disk
                            if (ClaudeGuard.Block(it, files.Select(f => MiniJson.Str(f, "path")))) { it.Speed = 0; continue; }   // a program Claude asked for: not kept
                            if (it.Hold) { it.State = "place"; it.Speed = 0; continue; }   // its folder is next (Incoming.cs)
                            done.Add(it);
                            if (WantsUnzip(st, it) && it.Unzip.Length == 0 && File.Exists(it.Path) && Unpack.IsArchive(it.Path)) it.Unzip = "wait";
                            if (it.NoSort) DlKeep.Add(it.Path);
                            if (it.Kind == "torrent" && Directory.Exists(it.Path)) DlSortTo.Pack(st, it.Path, it.NoSort);
                        }
                        if (state == "error")
                        {
                            it.Error = status == "removed" ? "Stopped outside Refill." : Friendly(MiniJson.Str(o, "errorCode"), MiniJson.Str(o, "errorMessage"), SiteOf(it));
                            if (status == "error") Log.Write("aria2 error " + MiniJson.Str(o, "errorCode") + ": " + Regex.Replace(MiniJson.Str(o, "errorMessage") ?? "", @"\w+://\S+", "(link)"));   // its own words, for the log only
                            TryAria("aria2.removeDownloadResult", it.Gid);
                            if (status == "error" && TryLater(it, MiniJson.Str(o, "errorCode"), MiniJson.Str(o, "errorMessage"), offline)) state = it.State;
                        }
                    }
                    if (state == "error" || state == "done") it.Speed = 0;
                    // a torrent waiting for you to pick files: with only one file there's nothing to pick, so it just starts
                    if (it.Pick && state == "paused" && files.Count > 0 && !files.Any(f => (MiniJson.Str(f, "path") ?? "").StartsWith("[METADATA]")) && files.Count < 2)
                    {
                        TryAria("aria2.unpause", it.Gid);
                        it.Pick = false; it.State = "waiting"; changed = true;
                    }
                }
                if (ensure) changed |= Arrange(st, items, all, queue);
                Strays(all, items);
                return (changed, items);
            });
            After(st, done);
            // speeds aren't saved, so copy them onto the list we hand back
            finished = done;
            problem = prob;
            return list;
        }

        // a download aria2 has that no row in the list stands for (the list couldn't be saved just after it was added): it would
        // download unseen, so it is stopped once it has been without a row for two minutes
        static readonly Dictionary<string, DateTime> strays = new Dictionary<string, DateTime>();
        static void Strays(Dictionary<string, Dictionary<string, object>> all, List<DlItem> items)
        {
            var rows = new HashSet<string>(items.Select(i => i.Gid).Where(g => g.Length > 0));
            var now = DateTime.UtcNow;
            var found = all.Where(p => p.Key.Length > 0 && !rows.Contains(p.Key) && !rows.Contains(MiniJson.Str(p.Value, "following") ?? "")
                && (MiniJson.Str(p.Value, "status") == "active" || MiniJson.Str(p.Value, "status") == "waiting" || MiniJson.Str(p.Value, "status") == "paused")).Select(p => p.Key).ToList();
            foreach (var gone in strays.Keys.Where(k => !found.Contains(k)).ToList()) strays.Remove(gone);
            foreach (var gid in found)
                if (!strays.TryGetValue(gid, out var since)) strays[gid] = now;
                else if (now - since > StrayTime) { TryAria("aria2.forceRemove", gid); strays.Remove(gid); Log.Write("stopped a download that had no row in the list"); }
        }
        static DateTime strayLook = DateTime.MinValue;
        internal static TimeSpan StrayTime = TimeSpan.FromMinutes(2);

        internal static Action<string> BinHook;   // tests: never the real Recycle Bin
        static void ToBin(string path)
        {
            if (BinHook != null) { BinHook(path); return; }
            try
            {
                var t = new Thread(() => { try { Native.Recycle(path); } catch (Exception hid) { Log.Hidden(hid); } }) { IsBackground = true };
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) t.SetApartmentState(ApartmentState.STA); else { File.Delete(path); return; }
                t.Start(); t.Join(20000);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        static readonly HashSet<string> TextExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".svg", ".txt", ".md", ".csv" };

        // "report.pdf" that is really a sign-in or error page. Only for endings whose files never start like a web page: a
        // source file or a template (.vue, .hbs, .cshtml and many more) may well
        public static bool IsWebPageInstead(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || TextExt.Contains(Path.GetExtension(path)) || Classifier.ByExtension(path) == null || !File.Exists(path)) return false;
                var b = new byte[256];
                int n;
                using (var f = File.OpenRead(path)) n = f.Read(b, 0, b.Length);
                string head = Encoding.UTF8.GetString(b, 0, n).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                return head.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static void TryAria(string method, params object[] a) { try { Aria2.Call(method, a); } catch (Exception hid) { Log.Hidden(hid); } }

        static string AriaPath(DlItem it)
        {
            try
            {
                var o = Aria2.Call("aria2.tellStatus", it.Gid, new[] { "files" }) as Dictionary<string, object>;
                var first = MiniJson.Arr(o, "files")?.OfType<Dictionary<string, object>>().Select(f => MiniJson.Str(f, "path")).FirstOrDefault(p => !string.IsNullOrEmpty(p));
                return TopPath(it.Dir, null, first);
            }
            catch { return ""; }
        }

        // where a download lives: a torrent's top folder (or its one file) from the first file's real path, since aria2 escapes
        // characters Windows can't take (| " ? *) on disk but not in the torrent's name; a plain download's own file
        internal static string TopPath(string where, string btName, string first)
        {
            try
            {
                string f = string.IsNullOrEmpty(first) || first.StartsWith("[METADATA]") ? null : Path.GetFullPath(first.Replace('/', Path.DirectorySeparatorChar));
                if (string.IsNullOrEmpty(btName)) return f ?? "";
                if (f != null && !string.IsNullOrEmpty(where))
                {
                    string root = Path.GetFullPath(where).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (f.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        string rel = f.Substring(root.Length);
                        int cut = rel.IndexOf(Path.DirectorySeparatorChar);
                        return Path.Combine(root, cut < 0 ? rel : rel.Substring(0, cut));
                    }
                }
                return btName.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || btName.IndexOfAny(new[] { '|', '"', '?', '*', '<', '>', ':', '/', '\\' }) >= 0 || btName.Trim('.', ' ').Length == 0
                    ? "" : Path.Combine(where ?? "", btName);
            }
            catch { return ""; }
        }

        // aria2 lost track of it: the file only counts as finished when it is really this download (right size, written after it was added)
        internal static bool LooksFinished(DlItem it)
        {
            try
            {
                if (it.Path.Length == 0 || !File.Exists(it.Path) || File.Exists(it.Path + ".aria2")) return false;
                var fi = new FileInfo(it.Path);
                if (it.Size > 0 ? fi.Length != it.Size : fi.Length == 0) return false;
                return fi.LastWriteTimeUtc >= it.Added.AddMinutes(-2);
            }
            catch { return false; }
        }

        // a download just finished: a file that came with no ending (a picture link with no .jpg) gets the one its bytes
        // say, so it opens, previews and sorts like any other; and it gets the same "came from the internet" mark a browser
        // gives (Windows warns before running it, and rules by site can see where it came from)
        internal static void Landed(DlItem it)
        {
            if (it.Torrent || it.Kind == "gallery" || !File.Exists(it.Path)) return;
            try
            {
                string better = Sniff.NameWithEnding(it.Path);
                if (better != null)
                {
                    string dst = Mover.FreeName(Path.GetDirectoryName(it.Path), better);
                    File.Move(it.Path, dst);
                    Log.Write("download had no file ending: " + Path.GetFileName(it.Path) + " -> " + Path.GetFileName(dst));
                    it.Path = dst; it.Name = Path.GetFileName(dst);
                }
            }
            catch (Exception ex) { Log.Write("couldn't add a file ending to " + it.Path + ": " + ex.Message); }
            MarkFromWeb(it.Path, it.Link.Length > 0 && IsWebLink(it.Link) ? it.Link : it.Url, it.Referer);
        }

        // the files of every torrent aria2 has, with the site a .torrent came from when there was one (a magnet has none)
        internal static void MarkTorrents(Dictionary<string, Dictionary<string, object>> all, List<DlItem> items)
        {
            foreach (var pair in all)
            {
                // a magnet or a .torrent link is followed by the real download under a new id
                var it = items.FirstOrDefault(i => i.Gid == pair.Key || all.TryGetValue(i.Gid, out var first) && (MiniJson.Arr(first, "followedBy")?.OfType<string>().Contains(pair.Key) ?? false));
                WebMark.Torrent(pair.Value, MarkText(it == null ? "" : it.Link.Length > 0 && IsWebLink(it.Link) ? it.Link : it.Url, it?.Referer));
            }
        }

        // Zone.Identifier, as Chrome and Edge write it (the address only, never cookies or a query string with a token)
        static byte[] MarkText(string url, string referer)
        {
            string Clean(string u) { if (!Uri.TryCreate(u ?? "", UriKind.Absolute, out var x) || (x.Scheme != "http" && x.Scheme != "https")) return null; return x.GetLeftPart(UriPartial.Path); }
            var sb = new System.Text.StringBuilder("[ZoneTransfer]\r\nZoneId=3\r\n");
            string rf = Clean(referer), hu = Clean(url);
            if (rf != null) sb.Append("ReferrerUrl=" + rf + "\r\n");
            if (hu != null) sb.Append("HostUrl=" + hu + "\r\n");
            return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
        }

        internal static void MarkFromWeb(string path, string url, string referer)
        {
            try
            {
                if (!IsWebLink(url ?? "") || !File.Exists(path) || Native.ReadStream(path, "Zone.Identifier") != null) return;
                WebMark.Put(path, MarkText(url, referer));
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        static long ParseL(string s) => long.TryParse(s ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;

        // aria2's exit codes in words (https://aria2.github.io/manual/en/html/aria2c.html#exit-status)
        public static string Friendly(string code, string msg, string site = "")
        {
            if (Dropped(code, msg)) return Unreached(site) + ThenRetry;
            switch (code)
            {
                case "3": return "The file isn't there any more (404).";
                case "4": return "The site wouldn't send it (too many tries, or it wants you signed in).";
                case "5": return "Too slow, aria2 gave up. Retry to try again.";
                case "8": return CantResume;
                case "9": return "Not enough disk space.";
                case "13": case "12": return "A file with that name is already there.";
                case "15": case "16": case "17": return "Couldn't write the file (folder missing or in use).";
                case "22": return "The site said no (it may want you signed in, or the link expired).";
                case "24": return "The site wants a sign-in. Send it from the browser extension so your cookies come along.";
                case "29": return (site.Length > 0 ? site : "The site") + " is busy. Try again in a few minutes.";
                default:
                    if (Regex.IsMatch(msg ?? "", "certificate|SSL|TLS", RegexOptions.IgnoreCase)) return "Couldn't make a safe connection to " + (site.Length > 0 ? site : "the site") + ".";
                    return "The download stopped. Retry to try again.";
            }
        }

        // ------------------------------------------------------------ actions on one item
        static string With(string id, Func<DlItem, List<DlItem>, string> f) =>
            DlStore.Update<string>(l => { var it = l.FirstOrDefault(x => x.Id == id); if (it == null) return (false, "It's no longer in the list."); return (true, f(it, l)); });

        // "Start at…": a time of day, the next time it comes round (null when it isn't a time)
        public static DateTime? ParseStart(string text, DateTime now)
        {
            string[] formats = { "H:mm", "HH:mm", "h:mm tt", "h:mmtt", "h tt", "htt", "H.mm" };
            if (!DateTime.TryParseExact((text ?? "").Trim().ToUpperInvariant(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var t)) return null;
            var at = now.Date + t.TimeOfDay;
            return at > now ? at : at.AddDays(1);
        }

        // holds a download (paused) until then; the watcher starts it
        public static string StartAt(string id, DateTime utc)
        {
            var it0 = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (it0 != null && it0.InAria) Aria2.Ping();
            return With(id, (it, l) =>
            {
                if (it.Kind == "video" || it.Kind == "osu") { it.State = "paused"; it.Speed = 0; }
                else if (!it.InAria) return "Only a download that hasn't finished can wait for a time.";
                else if (it.Held) { it.Held = false; it.State = "paused"; }
                else if (it.State != "paused") try { Aria2.Call("aria2.forcePause", it.Gid); it.State = "paused"; } catch (Exception ex) { return ex.Message; }
                it.StartAt = utc;
                return null;
            });
        }

        public static void StartDue(Settings st, List<DlItem> list)
        {
            var now = DateTime.UtcNow;
            foreach (var x in list.Where(x => x.State == "paused" && x.StartAt != DateTime.MinValue && x.StartAt <= now).ToList())
            {
                string err = Resume(st, x.Id);
                if (err != null) Log.Write("start at: " + x.Name + ": " + err);
            }
        }

        public static string Pause(string id) => With(id, (it, l) =>
        {
            it.StartAt = DateTime.MinValue;   // paused by hand: it waits for him
            if (it.Held) { it.Held = false; it.State = "paused"; it.Speed = 0; return null; }   // aria2 has it paused already
            if (it.Kind == "video" || it.Kind == "osu") { if (it.State == "active" || it.State == "waiting") { it.State = "paused"; it.Speed = 0; } return null; }   // the run stops; what it had so far stays for Resume
            if (it.State == "job") return "It's still with " + it.Source + ".";
            if (!it.InAria) return null;
            Aria2.Ping();   // finds aria2 again if it was restarted, or if this process has never talked to it
            try { Aria2.Call("aria2.forcePause", it.Gid); it.State = "paused"; return null; } catch (Exception ex) { return ex.Message; }
        });

        public static string Resume(Settings st, string id)
        {
            var v0 = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (v0 != null && v0.Kind != "video" && v0.Kind != "osu" && v0.State == "paused" && v0.Gid.Length == 0) return Retry(st, id);
            if (v0 != null && (v0.Kind == "video" || v0.Kind == "osu"))   // a video needs no aria2: the watcher picks it up again
                return With(id, (it, l) => { if (it.State == "paused") { it.State = "waiting"; it.Error = ""; it.StartAt = DateTime.MinValue; OsuQueue.Unqueue(it); } return null; });
            string err = Aria2.EnsureRunning(st);
            if (err != null) return err;
            return With(id, (it, l) =>
            {
                if (!it.InAria) return null;
                try { Aria2.Call("aria2.unpause", it.Gid); it.State = "waiting"; it.Pick = false; it.StartAt = DateTime.MinValue; return null; } catch (Exception ex) { return ex.Message; }
            });
        }

        // stops it, takes it off the list and deletes what was downloaded so far (finished files stay)
        public static string Cancel(string id)
        {
            // a job at TorBox / Real-Debrid is taken off the service too (outside the list's lock: it's a web call)
            var peek = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (peek != null && peek.Kind == "debrid") RemoteDelete(PeekSettings(), peek);
            return CancelRow(id);
        }

        internal static Func<Settings> SettingsHook;   // tests
        static Settings PeekSettings() { try { return SettingsHook != null ? SettingsHook() : Settings.Load(); } catch { return new Settings(); } }

        static string CancelRow(string id) => With(id, (it, l) =>
        {
            if (it.Kind == "video") { l.Remove(it); VideoQueue.Discard(it.Id); return null; }
            if (it.Kind == "osu") { l.Remove(it); OsuQueue.Stop(it.Id); return null; }   // the run notices it is gone and stops
            if (it.State == "place")
            {
                if (!LeaseFree(it, DateTime.UtcNow)) return "It's being moved to its folder right now.";
                ToBin(it.Path);
                if (File.Exists(it.Path)) { it.Asker = ""; it.To = Auto; return "Windows couldn't put it in the Recycle Bin, so it's kept."; }
                l.Remove(it);
                Incoming.Drop(it.Dir, ToBin);
                return null;
            }
            var torrentFiles = new List<string>();   // asked before it is removed: what a torrent wrote inside its folder
            if (it.InAria) Aria2.Ping();             // finds aria2 again if it was restarted since this process last talked to it
            if (it.InAria && it.Kind == "torrent" && it.State != "done")
                try
                {
                    if (Aria2.Call("aria2.getFiles", it.Gid) is List<object> got)
                        torrentFiles.AddRange(got.OfType<Dictionary<string, object>>().Select(f => MiniJson.Str(f, "path") ?? "").Where(p => p.Length > 0));
                }
                catch (Exception hid) { Log.Hidden(hid); }
            if (it.InAria && it.Path.Length == 0) it.Path = AriaPath(it);   // only just started: ask where it is writing
            if (it.InAria) { TryAria("aria2.forceRemove", it.Gid); Thread.Sleep(150); TryAria("aria2.removeDownloadResult", it.Gid); }
            if (it.State != "done" && it.Path.Length > 0 && !l.Any(x => x.Id != it.Id && x.Path.Length > 0 && Paths.Same(x.Path, it.Path)))
            {
                // only the half-done file aria2 was writing (it leaves "<file>.aria2" beside it)
                try
                {
                    if (Directory.Exists(it.Path)) DeleteTorrentFolder(it.Path, torrentFiles);
                    else if (File.Exists(it.Path + ".aria2")) DeleteHalf(it.Path);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            if (it.Hold) Incoming.Drop(it.Dir, ToBin);
            l.Remove(it);
            if (it.Kind == "gallery" || it.Kind == "debrid") l.RemoveAll(x => x.Parent == it.Id && x.Unfinished && !x.InAria);
            return null;
        });

        // the half file first, then its "<file>.aria2": while the half file is there, that is what keeps the sorter from
        // taking it for a finished one. aria2 or an antivirus can hold it for a moment; if it stays held, both stay
        internal static void DeleteHalf(string path)
        {
            for (int go = 0; go < 10 && File.Exists(path); go++)
                try { File.Delete(path); }
                catch (Exception ex) { if (go == 9) Log.Write("cancel: " + ex.Message); else Thread.Sleep(100); }
            if (!File.Exists(path)) File.Delete(path + ".aria2");
        }

        // a cancelled torrent's half files: only the files the torrent itself lists, then the folders that left empty.
        // Without that list everything stays, with "<folder>.aria2" beside it so the sorter never moves it as finished.
        internal static void DeleteTorrentFolder(string folder, List<string> files)
        {
            if (files.Count == 0) return;
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            bool held = false;   // aria2 or an antivirus can hold one for a moment, as in DeleteHalf
            int tries = 10;      // for all of them together: a cancel never waits long
            foreach (var f in files)
            {
                try
                {
                    string p = Path.GetFullPath(f.Replace('/', Path.DirectorySeparatorChar));
                    if (!p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    while (File.Exists(p))
                        try { File.Delete(p); }
                        catch (Exception ex) { if (tries-- > 0) Thread.Sleep(100); else { held = true; Log.Write("cancel: " + ex.Message); break; } }
                }
                catch (Exception ex) { Log.Write("cancel: " + ex.Message); }
            }
            var dirs = new List<string>();
            FileOps.Walk(folder, f => { if (f is DirectoryInfo && !FileOps.IsLink(f)) dirs.Add(f.FullName); return true; });
            foreach (var d in dirs.OrderByDescending(d => d.Length).Concat(new[] { folder }))
                try { if (Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d); } catch (Exception hid) { Log.Hidden(hid); }
            if (held) return;   // a half file is still there: the marker keeps the sorter off it
            if (File.Exists(folder.TrimEnd('\\', '/') + ".aria2")) File.Delete(folder.TrimEnd('\\', '/') + ".aria2");
        }

        // finished or failed: off the list, the file stays
        public static string Forget(string id) => With(id, (it, l) => { if (it.InAria || it.State == "place") return "Cancel it first."; if (it.Hold) Incoming.Drop(it.Dir, ToBin); l.Remove(it); return null; });

        public static void ClearFinished() => DlStore.Update(l => l.RemoveAll(x => x.State == "done" && !x.Unfinished) > 0);
        public static void ClearFinishedOsu() => DlStore.Update(l => l.RemoveAll(x => x.Kind == "osu" && !OsuQueue.IsRender(x) && x.State == "done" && !x.Unfinished) > 0);

        public static string Retry(Settings st, string id)
        {
            var it0 = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (it0 == null) return "It's no longer in the list.";
            if (it0.Kind == "video" || it0.Kind == "osu")
                return With(id, (it, l) => { it.State = "waiting"; it.Error = ""; it.Need = ""; it.Told = ""; it.Speed = 0; it.Lease = ""; it.Tries = 0; it.StartAt = DateTime.MinValue; return null; });
            if (it0.Kind == "debrid" || it0.Kind == "gallery")
                return With(id, (it, l) => { it.State = "job"; it.Job = it.Kind == "gallery" ? "find" : it.Torrent ? (it.Remote.Length > 0 ? "wait" : "add") : "unrestrict"; it.Error = ""; it.Lease = ""; it.StallKey = ""; it.StallAt = DateTime.MinValue; return null; });
            string err = Aria2.EnsureRunning(st);
            if (err != null) return err;
            string link = CanFreshen(it0) ? FreshLink(st, it0) : null;
            if (link != null) it0.Url = link;   // the cookie check below looks at the address aria2 will get
            var target = it0.InAria && it0.Gid.Length > 0 ? default((string, string)?) : CookieTarget(it0);
            return With(id, (it, l) =>
            {
                it.StartAt = DateTime.MinValue;
                if (it.State == "error") it.Tries = 0;   // he pressed Retry: it waits and tries by itself again before it says it can't
                if (it.InAria && it.Gid.Length > 0) { TryAria("aria2.unpause", it.Gid); return null; }
                if (link != null) it.Url = link;
                ClearDeadHalf(it);
                if (it.Gid.Length > 0) TryAria("aria2.removeDownloadResult", it.Gid);
                // aria2 carries on from the half-done file when its .aria2 is still there
                try { it.Gid = AriaAdd(it, false, target, null); } catch (Exception ex) { return "aria2 couldn't take it: " + ex.Message; }
                it.State = "waiting"; it.Error = ""; it.Told = "";
                Aria2.SaveSoon();
                return null;
            });
        }

        // a failed download with a fresh link (an expired one from a file host, a mirror): same name, same folder, and aria2
        // carries on from the half-done part when the file is the same
        public static string Relink(Settings st, string id, string url)
        {
            url = (url ?? "").Trim();
            if (!IsWebLink(url)) return "That isn't a web link. Paste one that starts with http.";
            var it0 = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (it0 == null) return "It's no longer in the list.";
            if (it0.Kind != "file") return "Only a single file can take a new link.";
            if (it0.State != "error") return "Only a download that stopped with an error can take a new link.";
            string err = With(id, (it, l) =>
            {
                if (it.Name.Length == 0) it.Name = NameFromUrl(it.Url);   // keep the name it had, not the new link's
                if (!SiteCookies.Allowed(it.Url, url)) it.Cookie = "";   // the old site's sign-in doesn't follow to another site
                it.Url = url; it.Error = "";
                return null;
            });
            return err ?? Retry(st, id);
        }

        public static string Limit(string id, int kb) => With(id, (it, l) =>
        {
            it.LimitKB = Math.Max(0, kb);
            if (it.InAria) Aria2.Ping();
            if (it.InAria) try { Aria2.Call("aria2.changeOption", it.Gid, new Dictionary<string, object> { ["max-download-limit"] = Aria2.Limit(it.LimitKB) }); } catch (Exception ex) { return ex.Message; }
            return null;
        });

        public static string ToTop(string id) => With(id, (it, l) =>
        {
            if (it.State != "waiting" && it.State != "paused") return null;
            long next = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (it.Kind == "video") { it.Next = next; it.State = "waiting"; it.Held = false; it.StartAt = DateTime.MinValue; return null; }
            Aria2.Ping();
            try
            {
                Aria2.Call("aria2.changePosition", it.Gid, 0, "POS_SET");
                if (it.State == "paused" || it.Held) { Aria2.Call("aria2.unpause", it.Gid); it.State = "waiting"; it.Held = false; it.StartAt = DateTime.MinValue; }
                it.Next = next;   // so the line is kept that way
            } catch (Exception ex) { return ex.Message; }
            return null;
        });

        // the low disk guard (power-up): with less than DlMinFreeMB free on the downloads drive, running downloads pause
        // instead of failing half way. Returns a note the first time it steps in, else null.
        public static Func<string, long> FreeBytes = Native.FreeBytes;
        static bool diskPaused;
        public static string DiskGuard(Settings st, List<DlItem> list) => TooBigForDrive(st, list) ?? LowDisk(st, list);

        // a download whose size is known and can't fit on its drive pauses now, not hours later with the drive full
        static string TooBigForDrive(Settings st, List<DlItem> list)
        {
            string note = null;
            foreach (var x in list.Where(x => x.InAria && x.Kind != "video" && x.Size > 0 && (x.State == "active" || x.State == "waiting")).ToList())
            {
                long free = FreeBytes(x.Dir.Length > 0 ? x.Dir : st.DownloadDir), need = x.Size - x.Have;
                if (free < 0 || need <= free) continue;
                Pause(x.Id);
                x.State = "paused";
                note = x.Name + " needs " + Fmt.Bytes(need) + " and only " + Fmt.Bytes(free) + " is free, so it's paused. Free some space, then press Resume.";
                Log.Write(note);
            }
            return note;
        }

        static string LowDisk(Settings st, List<DlItem> list)
        {
            if (st.DlMinFreeMB <= 0) { diskPaused = false; return null; }
            var running = list.Where(x => (x.InAria || x.Kind == "video") && (x.State == "active" || x.State == "waiting")).ToList();
            if (running.Count == 0) { diskPaused = false; return null; }
            // every drive downloads are going to (the Quick Download window can pick another one), not only the main folder's
            long limit = st.DlMinFreeMB * 1024L * 1024L, free = -1;
            var low = new List<DlItem>();
            foreach (var g in running.GroupBy(x => Root(x.Dir.Length > 0 ? x.Dir : st.DownloadDir), StringComparer.OrdinalIgnoreCase))
            {
                long f = FreeBytes(g.First().Dir.Length > 0 ? g.First().Dir : st.DownloadDir);
                if (f >= 0 && f < limit) { low.AddRange(g); free = free < 0 ? f : Math.Min(free, f); }
            }
            if (low.Count == 0) { diskPaused = false; return null; }
            if (diskPaused) return null;
            diskPaused = true;
            Hold(low);
            string note = "Only " + Fmt.Bytes(Math.Max(0, free)) + " left on the drive. Free some space, then press Resume all on the Downloads page.";
            Log.Write(note);
            return note;
        }
        public static void ResetDiskGuardForTest() => diskPaused = false;
        static string Root(string dir) { try { return Path.GetPathRoot(Path.GetFullPath(dir)) ?? ""; } catch { return ""; } }

        // pauses just these (the low disk guard). Ones waiting for a time of their own keep it.
        static void Hold(List<DlItem> which)
        {
            bool aria = Aria2.Ping();
            var ids = new HashSet<string>(which.Select(x => x.Id));
            DlStore.Update(l =>
            {
                foreach (var x in l.Where(x => ids.Contains(x.Id) && (x.State == "active" || x.State == "waiting")))
                {
                    if (x.InAria && aria && !x.Held) TryAria("aria2.forcePause", x.Gid);
                    x.Held = false;
                    x.State = "paused"; x.Speed = 0;
                }
                return true;
            });
        }

        public static string PauseAll()
        {
            try
            {
                if (Aria2.Ping()) Aria2.Call("aria2.forcePauseAll");
                DlStore.Update(l =>
                {
                    foreach (var x in l)
                    {
                        // videos and osu! jobs aren't aria2's: their run stops when it sees this, and carries on at Resume
                        if (x.InAria || (x.Kind == "video" || x.Kind == "osu") && (x.State == "active" || x.State == "waiting")) { x.State = "paused"; x.Speed = 0; }
                        x.StartAt = DateTime.MinValue; x.Held = false;
                    }
                    return true;
                });
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static string ResumeAll(Settings st)
        {
            string err = Aria2.EnsureRunning(st);
            if (err != null) return err;
            try
            {
                // torrents still waiting for you to pick their files stay paused
                DlStore.Update(l =>
                {
                    foreach (var x in l.Where(x => x.InAria && x.State == "paused" && !x.Pick)) { TryAria("aria2.unpause", x.Gid); x.State = "waiting"; x.StartAt = DateTime.MinValue; }
                    foreach (var x in l.Where(x => (x.Kind == "video" || x.Kind == "osu") && x.State == "paused" && !OsuQueue.Waits(x))) { x.State = "waiting"; x.Error = ""; x.StartAt = DateTime.MinValue; }
                    return true;
                });
                // paused between two tries, so aria2 doesn't have them: they are handed over again
                foreach (var x in DlStore.Load().Where(x => x.State == "paused" && x.Gid.Length == 0 && (x.Kind == "file" || x.Kind == "torrent")).ToList()) err = Retry(st, x.Id) ?? err;
                return err;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // ------------------------------------------------------------ a torrent's files: which to get
        public class TorrentFile { public int Index; public string Path = ""; public long Size, Have; public bool Selected; }

        // the files in a torrent aria2 is handling (empty while a magnet's details are still on the way)
        public static List<TorrentFile> Files(string id)
        {
            var it = DlStore.Load().FirstOrDefault(x => x.Id == id);
            var res = new List<TorrentFile>();
            if (it == null || it.Kind != "torrent" || !it.InAria) return res;
            List<object> got;
            try { got = Aria2.Call("aria2.getFiles", it.Gid) as List<object>; } catch { return res; }
            if (got == null) return res;
            string root = it.Path.Length > 0 ? it.Path : it.Dir;
            foreach (var f in got.OfType<Dictionary<string, object>>())
            {
                string p = (MiniJson.Str(f, "path") ?? "").Replace('/', System.IO.Path.DirectorySeparatorChar);
                if (p.StartsWith("[METADATA]")) return new List<TorrentFile>();
                string shown = p;
                foreach (var b in new[] { root, it.Dir })
                {
                    if (b.Length == 0) continue;
                    try
                    {
                        string bb = System.IO.Path.GetFullPath(b).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                        if (System.IO.Path.GetFullPath(p).StartsWith(bb, StringComparison.OrdinalIgnoreCase)) { shown = System.IO.Path.GetFullPath(p).Substring(bb.Length); break; }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
                res.Add(new TorrentFile
                {
                    Index = (int)ParseL(MiniJson.Str(f, "index")), Path = shown, Size = ParseL(MiniJson.Str(f, "length")),
                    Have = ParseL(MiniJson.Str(f, "completedLength")), Selected = MiniJson.Str(f, "selected") != "false",
                });
            }
            return res;
        }

        // gets only these files (aria2's 1-based indexes) and starts the torrent if it was waiting for the pick
        public static string PickFiles(Settings st, string id, IEnumerable<int> indexes)
        {
            var pick = (indexes ?? Enumerable.Empty<int>()).Where(i => i > 0).Distinct().OrderBy(i => i).ToList();
            if (pick.Count == 0) return "Pick at least one file.";
            string err = Aria2.EnsureRunning(st);
            if (err != null) return err;
            return With(id, (it, l) =>
            {
                if (it.Kind != "torrent" || !it.InAria) return "That isn't a torrent Refill is downloading.";
                try
                {
                    Aria2.Call("aria2.changeOption", it.Gid, new Dictionary<string, object> { ["select-file"] = string.Join(",", pick.Select(i => i.ToString(CultureInfo.InvariantCulture))) });
                    if (it.Pick || it.State == "paused") { Aria2.Call("aria2.unpause", it.Gid); it.State = "waiting"; }
                    it.Pick = false;
                    it.PickFiles = string.Join(",", pick.Select(i => i.ToString(CultureInfo.InvariantCulture)));
                    return null;
                }
                catch (Exception ex) { return ex.Message; }
            });
        }

        // popups that were still held when Refill closed: they are told about again at the next start
        public static void Untell(IEnumerable<string> ids)
        {
            var set = new HashSet<string>(ids ?? new string[0]);
            if (set.Count == 0) return;
            DlStore.Update(l => { bool any = false; foreach (var x in l.Where(i => set.Contains(i.Id))) { x.Told = ""; any = true; } return any; });
        }

        // the watcher's popups: which finished / failed items it hasn't shown yet (and marks them shown)
        public static List<DlItem> TakeUntold()
        {
            return DlStore.Update<List<DlItem>>(l =>
            {
                var news = l.Where(x => (x.State == "done" || x.State == "error") && x.Told != x.State).ToList();
                foreach (var x in news) x.Told = x.State;
                return (news.Count > 0, news.Select(x => x.Copy()).ToList());
            });
        }

        // ------------------------------------------------------------ jobs: TorBox / Real-Debrid and gallery pages, a step at a time
        static int pumping;
        static string Me => System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);

        static bool LeaseFree(DlItem it, DateTime now)
        {
            if (it.Lease.Length == 0) return true;
            var p = it.Lease.Split('|');
            if (p.Length < 2 || !long.TryParse(p[1], out long t) || new DateTime(t, DateTimeKind.Utc) < now) return true;
            // held by a Refill process that has since exited (Exit during an unpack): no need to wait it out
            return int.TryParse(p[0], out int pid) && !Alive(pid);
        }

        static bool Alive(int pid)
        {
            try { using (var x = System.Diagnostics.Process.GetProcessById(pid)) return !x.HasExited; }
            catch (ArgumentException) { return false; }
            catch { return true; }
        }

        // works through waiting jobs; safe to call from several processes. Runs on a background thread.
        public static void Pump(Settings st, Func<string, (string title, List<string> images, string error)> findPictures = null)
        {
            if (Interlocked.Exchange(ref pumping, 1) == 1) return;
            try
            {
                for (int guard = 0; guard < 20; guard++)
                {
                    var now = DateTime.UtcNow;
                    // claim one job for 2 minutes
                    var job = DlStore.Update<DlItem>(l =>
                    {
                        var j = l.FirstOrDefault(x => x.State == "job" && LeaseFree(x, now));
                        if (j == null) return (false, null);
                        j.Lease = Me + "|" + now.AddMinutes(2).Ticks.ToString(CultureInfo.InvariantCulture);
                        return (true, j.Copy());
                    });
                    if (job == null) return;
                    try { Step(st, job, findPictures); }
                    catch (Exception ex) { Log.Write("download job: " + ex.Message); Finish(job.Id, it => { it.State = "error"; it.Error = ex.Message; }); }
                }
            }
            finally { Interlocked.Exchange(ref pumping, 0); }
        }

        // unpacking runs on its own thread (a big archive takes minutes and mustn't hold up the list)
        static int unpacking;
        public static void StartUnpacking(List<DlItem> list)
        {
            if (!list.Any(x => x.State == "done" && (x.Unzip == "wait" || x.Unzip == "busy"))) return;
            if (Interlocked.Exchange(ref unpacking, 1) == 1) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try { for (int guard = 0; guard < 50 && UnpackOne(); guard++) { } }
                catch (Exception ex) { Log.Crash(ex); }
                finally { Interlocked.Exchange(ref unpacking, 0); }
            });
        }
        public static bool Unpacking => Volatile.Read(ref unpacking) == 1;

        // unpacks one finished archive that's waiting for it; false when there's none
        public static bool UnpackOne()
        {
            var now = DateTime.UtcNow;
            var it = DlStore.Update<DlItem>(l =>
            {
                var j = l.FirstOrDefault(x => x.State == "done" && (x.Unzip == "wait" || x.Unzip == "busy") && LeaseFree(x, now) && !PartsComing(l, x));
                if (j == null) return (false, null);
                j.Unzip = "busy";
                j.Lease = Me + "|" + now.AddHours(2).Ticks.ToString(CultureInfo.InvariantCulture);
                return (true, j.Copy());
            });
            if (it == null) return false;
            string folder = Unpack.Run(it.Path, out string why, byItself: it.UnzipPick != "asked", noPrograms: it.NoPrograms && it.UnzipPick != "asked");
            // "Extract and clean" (off by default): the archive goes to the Recycle Bin once its files are out; Undo brings it back
            bool recycled = false;
            // (no Recycle Bin there, or no room left in it: the archive stays). A split one goes with all its parts
            if (folder != null && CleanAfterUnpack() && File.Exists(it.Path) && Native.CanRecycle(it.Path))
            {
                var parts = ArchiveSet.Parts(it.Path); var room = new BinRoom();
                if (parts.All(f => room.Fits(f)))
                {
                    recycled = FileOps.OnSta(() => Native.Recycle(it.Path));
                    if (recycled) foreach (var f in parts.Where(f => !Paths.Same(f, it.Path))) if (!FileOps.OnSta(() => Native.Recycle(f))) Log.Write("couldn't recycle " + Path.GetFileName(f));
                }
            }
            Finish(it.Id, x => { x.Unzip = folder != null ? (recycled ? "recycled" : "done") : why; x.UnzipTo = folder != null && File.Exists(folder) ? folder : ""; x.Lease = ""; });
            if (folder != null) { Log.Write("unpacked " + Path.GetFileName(it.Path) + " to " + folder); if (it.NoSort) DlKeep.Add(folder); }
            return true;
        }

        // a split archive waits for the parts still on their way
        internal static bool PartsComing(List<DlItem> list, DlItem it) => list.Any(x => x.Id != it.Id && x.State != "done" && x.Unfinished
            && ArchiveSet.Same(x.Path.Length > 0 ? x.Path : Path.Combine(x.Dir, x.Name), it.Path));

        public static Func<bool> CleanAfterUnpack = () => { try { return Settings.Load().DlUnzipRecycle; } catch { return false; } };

        // Undo for "Extract and clean": the archive comes back from the Recycle Bin
        public static string Unrecycle(string id) => With(id, (it, l) =>
        {
            if (it.Unzip != "recycled") return null;
            if (!File.Exists(it.Path) && !FileOps.OnSta(() => Native.Unrecycle(it.Path, it.Size))) return "Couldn't find it in the Recycle Bin. It may have been emptied.";
            int gone = 0;   // a split one: its other parts too. One that can't come back doesn't leave the rest behind; the names have no end
            foreach (var part in ArchiveSet.Later(it.Path))
                if (File.Exists(part) || FileOps.OnSta(() => Native.Unrecycle(part))) gone = 0;
                else if (++gone == 3) break;
            string gap = ArchiveSet.Missing(it.Path);
            if (gap != null) return "The archive is back, but " + gap + " isn't in the Recycle Bin.";
            it.Unzip = "done";
            return null;
        });

        // "Temporary": Clean up suggests it once it's a few days old (Settings > Downloads says how many)
        public static string SetTemp(string id, bool on) => With(id, (it, l) =>
        {
            it.Temp = on;
            foreach (var kid in l.Where(x => x.Parent == id)) kid.Temp = on;
            return null;
        });

        // the window's "Unpack" on a finished archive
        public static string UnpackLater(string id) => With(id, (it, l) =>
        {
            if (it.State != "done" || !File.Exists(it.Path) || !Unpack.IsArchive(it.Path)) return "Only a finished zip, 7z or rar can be unpacked.";
            if (it.Unzip == "busy") return null;
            it.Unzip = "wait"; it.Lease = "";
            it.UnzipPick = "asked";   // clicked, so the "swells enormously" stop doesn't apply
            return null;
        });

        static bool Finish(string id, Action<DlItem> f, List<DlItem> add = null)
        {
            return DlStore.Update<bool>(l =>
            {
                var it = l.FirstOrDefault(x => x.Id == id);
                if (it == null) return (false, false);   // cancelled meanwhile
                f(it);
                if (add != null) l.AddRange(add);
                if (it.State == "gone") l.Remove(it);
                return (true, true);
            });
        }

        // the job is still in the list and this process still holds it (not cancelled, lease not taken over by another process)
        static bool StillMine(string id) => DlStore.Load().Any(x => x.Id == id && x.State == "job" && x.Lease.StartsWith(Me + "|", StringComparison.Ordinal));

        // a long step (many files to resolve) keeps its claim so another process doesn't start the same job
        static void Renew(string id) => Finish(id, it => { if (it.Lease.StartsWith(Me + "|", StringComparison.Ordinal)) it.Lease = Me + "|" + DateTime.UtcNow.AddMinutes(2).Ticks.ToString(CultureInfo.InvariantCulture); });

        static void Later(string id, int seconds, Action<DlItem> f = null) =>
            Finish(id, it => { if (it.State != "job") return; f?.Invoke(it); it.Lease = "wait|" + DateTime.UtcNow.AddSeconds(seconds).Ticks.ToString(CultureInfo.InvariantCulture); });

        // ---- the service has gone quiet? A job that reports the same thing for DebridGiveUpMin minutes is given up on.
        static bool GaveUp(Settings st, DlItem job, string key) =>
            job.StallAt != DateTime.MinValue && job.StallKey == key && Now() - job.StallAt >= TimeSpan.FromMinutes(Math.Max(1, st.DebridGiveUpMin));

        static void Mark(DlItem it, string key)
        {
            if (it.StallAt == DateTime.MinValue || it.StallKey != key) { it.StallKey = key; it.StallAt = Now(); }
        }

        static string ProgressKey(double progress, long size) => "p" + Math.Round(Math.Max(-1, progress) * 1000).ToString(CultureInfo.InvariantCulture) + "|" + size.ToString(CultureInfo.InvariantCulture);

        // takes the job off TorBox / Real-Debrid (best effort: a failed call is only logged)
        static void RemoteDelete(Settings st, DlItem job)
        {
            if (job == null || job.Kind != "debrid" || job.Remote.Length == 0 || st == null || !st.HasDebrid) return;
            try
            {
                if (!client.DeleteAsync(st.Debrid, st.DebridKey, job.Remote, !job.Torrent, CancellationToken.None).GetAwaiter().GetResult())
                    Log.Write("couldn't delete " + job.Remote + " at " + DebridClient.ProviderDisplayName(st.Debrid));
            }
            catch (Exception ex) { Log.Write("delete at the service: " + ex.Message); }
        }

        // The service can't (or shouldn't) have it: take it off there and let aria2 download the original link / magnet instead.
        // viaUser: the row's "Download it myself instead" (no lease to check). Returns false when it couldn't be handed to aria2.
        static bool Direct(Settings st, DlItem job, string note, bool viaUser)
        {
            RemoteDelete(st, job);
            string err = (EnsureAriaHook ?? Aria2.EnsureRunning)(st);
            if (err != null) { Finish(job.Id, it => { it.State = "error"; it.Error = err; it.Remote = ""; it.Lease = ""; }); return false; }
            if (!viaUser && !StillMine(job.Id)) return false;   // cancelled meanwhile
            var work = job.Copy();
            work.Kind = job.Torrent ? "torrent" : "file";
            work.Pick = job.Torrent && st.DlPick;
            work.Torrent = false; work.Gid = "";
            string gid;
            try { gid = (AriaAddHook ?? AriaAdd)(work, false); }
            catch (Exception ex) { Finish(job.Id, it => { it.State = "error"; it.Error = "aria2 couldn't take it: " + ex.Message; it.Remote = ""; it.Lease = ""; }); return false; }
            return Finish(job.Id, it =>
            {
                it.Kind = work.Kind; it.Pick = work.Pick; it.Torrent = false; it.Gid = gid; it.State = "waiting"; it.Held = work.Held;
                it.Job = ""; it.Remote = ""; it.Lease = ""; it.JobPct = -1; it.Source = ""; it.Note = note; it.Error = "";
                it.StallKey = ""; it.StallAt = DateTime.MinValue;
            });
        }

        static string WhatNote(Settings st, DlItem job) => DebridClient.ProviderDisplayName(st.Debrid) + " couldn't get it, downloading it " + (job.Torrent ? "over P2P" : "directly");

        // something went wrong at the service. A wrong key is shown as it is; too big for the plan or a size limit always goes to aria2;
        // anything else goes to aria2 too unless Settings says "Show an error".
        static void Trouble(Settings st, DlItem job, DebridStatus status, string message)
        {
            if (status == DebridStatus.InvalidApiKey) { Fail(job.Id, message); return; }
            bool over = (status == DebridStatus.Error || status == DebridStatus.QuotaExceeded) && DebridClient.IsSizeText(message);
            if (over || st.DebridFallback != "error") { Direct(st, job, over ? OverNote(st, job.Torrent) : WhatNote(st, job), false); return; }
            RemoteDelete(st, job);
            Finish(job.Id, it => { it.State = "error"; it.Error = message; it.Remote = ""; it.Lease = ""; it.StallKey = ""; it.StallAt = DateTime.MinValue; });
        }

        internal static Func<bool> OnlineHook;   // tests
        static bool Online()
        {
            try
            {
                if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return false;
                return System.Net.Dns.GetHostAddresses("www.microsoft.com").Length > 0;
            }
            catch { return false; }
        }

        // Refill gave up waiting (the service stopped moving, or couldn't be reached for the whole time)
        static void Direct2(Settings st, DlItem job, DebridStatus why)
        {
            if (why == DebridStatus.NetworkError && job.Torrent && !(OnlineHook ?? Online)())
            {
                Later(job.Id, 30, it => { it.StallKey = ""; it.StallAt = DateTime.MinValue; });   // this PC is offline: start the clock again later
                return;
            }
            string name = DebridClient.ProviderDisplayName(st.Debrid);
            string text = why == DebridStatus.Timeout || why == DebridStatus.NetworkError ? name + " has not made progress for " + Math.Max(1, st.DebridGiveUpMin) + " minutes" : name + " couldn't get it";
            Trouble(st, job, DebridStatus.Failed, text);
        }

        // the row's "Download it myself instead": off the service, onto aria2, whatever state the row is in
        public static string DownloadMyself(Settings st, string id)
        {
            var job = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (job == null) return "It's no longer in the list.";
            if (job.Kind != "debrid") return "That one isn't going through " + "a service.";
            return Direct(st, job, "Downloading it directly instead of through " + DebridClient.ProviderDisplayName(st.Debrid), true) ? null : (Item(id)?.Error ?? "It's no longer in the list.");
        }

        static DlItem Item(string id) => DlStore.Load().FirstOrDefault(x => x.Id == id);

        static void Fail(string id, string msg) => Finish(id, it => { it.State = "error"; it.Error = msg; it.Lease = ""; });

        static readonly DebridClient client = new DebridClient();
        public static DebridClient Client => client;

        static void Step(Settings st, DlItem job, Func<string, (string, List<string>, string)> findPictures)
        {
            var ct = CancellationToken.None;
            if (job.Kind == "gallery")
            {
                var urls = job.Extra;
                string title = job.Name;
                if (urls.Count == 0)
                {
                    var (t, imgs, err) = (findPictures ?? (at => GalleryGrab.Find(at, job.NoPrograms)))(job.Url);
                    if (err != null) { Fail(job.Id, err); return; }
                    urls = imgs;
                    if (!string.IsNullOrWhiteSpace(t)) title = CleanName(t);
                }
                if (job.NoPrograms)   // Claude asked for them
                {
                    int all = urls.Count; var seen = new Dictionary<string, bool>(StringComparer.Ordinal);
                    urls = urls.Where((u, i) => { if (i % 10 == 9) Renew(job.Id); return ClaudeGuard.PictureAllowed(u, seen); }).ToList();
                    if (all > 0 && urls.Count == 0) { Fail(job.Id, ClaudeGuard.HomeText); return; }
                }
                if (urls.Count == 0) { Fail(job.Id, "No pictures found on that page."); return; }
                AddChildren(st, job, title, urls.Select((u, i) => (u, GalleryGrab.FileNameFor(u, i, urls.Count), 0L)).ToList(), job.Url, isGallery: true);
                return;
            }
            if (job.Kind != "debrid") { Fail(job.Id, "Unknown job."); return; }
            if (!st.HasDebrid) { Fail(job.Id, "Add your TorBox or Real-Debrid key in Settings first."); return; }

            if (!job.Torrent)
            {
                var u = client.UnrestrictAsync(st.Debrid, st.DebridKey, job.Url, job.Remote, ct).GetAwaiter().GetResult();
                if (u.Status == DebridStatus.Uncached)
                {
                    // TorBox is fetching it: show how far, and give up when it stops moving or turns out to be too big
                    job.Remote = u.Message;
                    if (OverLimit(st, u.Size)) { Direct(st, job, OverNote(st, false), false); return; }
                    string key = ProgressKey(u.Progress, u.Size);
                    if (GaveUp(st, job, key)) { Direct2(st, job, DebridStatus.Timeout); return; }
                    Later(job.Id, 10, it => { it.Remote = u.Message; it.Job = "unrestrict"; it.JobPct = u.Progress >= 0 ? (int)Math.Round(Math.Min(1, u.Progress) * 100) : -1; if (u.Size > 0) it.Size = u.Size; Mark(it, key); });
                    return;
                }
                if (u.Status == DebridStatus.NetworkError || u.Status == DebridStatus.Timeout)
                {
                    // a passing network hiccup: keep the job (and its id at the service), but not forever
                    if (GaveUp(st, job, "net")) { Direct2(st, job, u.Status); return; }
                    Later(job.Id, 30, it => Mark(it, "net"));
                    return;
                }
                if (!u.IsOk) { Trouble(st, job, u.Status, u.Message); return; }
                job.Remote = u.Value.Remote ?? job.Remote;
                if (OverLimit(st, u.Value.Size)) { Direct(st, job, OverNote(st, false), false); return; }
                string name = CleanName(u.Value.Name).Length > 0 ? CleanName(u.Value.Name) : job.Name;
                bool rd = DebridClient.ProviderDisplayName(st.Debrid) == "Real-Debrid";
                AddChildren(st, job, "", new List<(string, string, long)> { (u.Value.Url, name, u.Value.Size) }, "", isGallery: false, froms: rd ? new List<string> { "rd:" + job.Url } : null);
                return;
            }

            if (job.Remote.Length == 0)
            {
                long known = File.Exists(job.Url) ? TorrentGet.SizeOfFile(job.Url) : TorrentGet.SizeOfMagnet(job.Url);
                if (OverLimit(st, known)) { Direct(st, job, OverNote(st, true), false); return; }
                var a = client.AddAsync(st.Debrid, st.DebridKey, job.Url, ct).GetAwaiter().GetResult();
                if (!a.IsOk)
                {
                    if (a.Status == DebridStatus.NetworkError || a.Status == DebridStatus.Timeout)
                    {
                        if (GaveUp(st, job, "net")) { Direct2(st, job, a.Status); return; }
                        Later(job.Id, 30, it => Mark(it, "net"));
                        return;
                    }
                    Trouble(st, job, a.Status, a.Message); return;
                }
                if (!Finish(job.Id, it => { it.Remote = a.Value; it.Job = "wait"; it.Lease = Me + "|" + DateTime.UtcNow.AddMinutes(2).Ticks.ToString(CultureInfo.InvariantCulture); }))
                {
                    job.Remote = a.Value; RemoteDelete(st, job);   // cancelled while it was being sent: take it back off the service
                    return;
                }
                job.Remote = a.Value;
            }
            var info = client.InfoAsync(st.Debrid, st.DebridKey, job.Remote, ct).GetAwaiter().GetResult();
            if (!info.IsOk)
            {
                if (info.Status == DebridStatus.NetworkError || info.Status == DebridStatus.Timeout)
                {
                    if (GaveUp(st, job, "net")) { Direct2(st, job, info.Status); return; }
                    Later(job.Id, 30, it => Mark(it, "net"));
                    return;
                }
                Trouble(st, job, info.Status, info.Message); return;
            }
            var tor = info.Value;
            long total = Math.Max(tor.TotalSize, tor.Files.Sum(f => f.SizeBytes));
            if (OverLimit(st, total)) { Direct(st, job, OverNote(st, true), false); return; }
            if (!tor.IsCached)
            {
                // the service is still fetching it: check again in a bit and show how far it is; give up when it stops moving
                string key = ProgressKey(tor.Progress, total);
                if (GaveUp(st, job, key)) { Direct2(st, job, DebridStatus.Timeout); return; }
                Later(job.Id, 15, it => { it.JobPct = tor.Progress >= 0 ? (int)Math.Round(Math.Min(1, tor.Progress) * 100) : -1; if (tor.Title.Length > 0) it.Name = CleanName(tor.Title); it.Size = total; Mark(it, key); });
                return;
            }
            if (tor.Files.Count == 0) { Fail(job.Id, "No files in it."); return; }
            var links = new List<(string, string, long)>();
            var froms = new List<string>();
            // Real-Debrid packed the files differently from the list (fewer links than files): get each link as it is, under the
            // name the service gives it, so no file is saved under another file's name
            bool ownLinks = tor.Files.All(tor.HasOwnLink);
            var files = ownLinks ? tor.Files : tor.Links.Select((x, i) => new DebridFile { Id = i, LinkIndex = i, FileName = "", Path = "" }).ToList();
            if (files.Count == 0) { Fail(job.Id, "No links from the service yet."); return; }
            for (int n = 0; n < files.Count; n++)
            {
                var f = files[n];
                var l = client.ResolveFileLinkAsync(st.Debrid, st.DebridKey, tor, f, ct).GetAwaiter().GetResult();
                if (!l.IsOk)
                {
                    if (l.Status == DebridStatus.NetworkError || l.Status == DebridStatus.Timeout) { Later(job.Id, 30, it => Mark(it, "net")); return; }
                    Trouble(st, job, l.Status, l.Message); return;
                }
                links.Add((l.Value, CleanName(f.FileName), f.SizeBytes));
                // the same pick ResolveFileLinkAsync makes for Real-Debrid
                string own = f.LinkIndex >= 0 && f.LinkIndex < tor.Links.Count ? tor.Links[f.LinkIndex] : tor.Links.Count > 0 ? tor.Links[0] : "";
                froms.Add(tor.Provider == "torbox" ? "tb:" + tor.TorrentId + ":" + f.Id.ToString(CultureInfo.InvariantCulture) : own.Length > 0 ? "rd:" + own : "");
                if (n % 10 == 9) Renew(job.Id);
            }
            string group = files.Count > 1 ? CleanName(tor.Title.Length > 0 ? tor.Title : job.Name) : "";
            AddChildren(st, job, group, links, "", isGallery: false, subfolderPaths: ownLinks && files.Count > 1 ? files.Select(f => f.Path).ToList() : null, froms: froms);
        }

        // the job is done: its files go to aria2 as downloads of their own, and the job row leaves the list
        static void AddChildren(Settings st, DlItem job, string group, List<(string url, string name, long size)> files, string referer, bool isGallery, List<string> subfolderPaths = null, List<string> froms = null)
        {
            string err = Aria2.EnsureRunning(st);
            if (err != null) { Fail(job.Id, err); return; }
            if (!StillMine(job.Id)) return;   // cancelled (or taken over) while its links were found: nothing goes to aria2
            string baseDir = job.Dir.Length > 0 ? job.Dir : st.DownloadDir;
            if (group.Length > 0) baseDir = Path.Combine(baseDir, group);
            if (job.NoSort && group.Length > 0) { try { Directory.CreateDirectory(baseDir); } catch (Exception hid) { Log.Hidden(hid); } DlKeep.Add(baseDir); }
            if (job.Torrent && group.Length > 0 && !job.NoSort) { try { Directory.CreateDirectory(baseDir); } catch (Exception hid) { Log.Hidden(hid); } DlSortTo.Pack(st, baseDir, false); }
            var kids = new List<DlItem>();
            var stayed = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < files.Count; i++)
            {
                var (url, name, size) = files[i];
                string dir = baseDir;
                // a torrent's own subfolders ("Season 1/ep1.mkv") stay as they were
                if (subfolderPaths != null && i < subfolderPaths.Count)
                {
                    var parts = (subfolderPaths[i] ?? "").Replace('\\', '/').Split('/').Select(CleanName).Where(x => x.Length > 0).ToList();
                    int root = string.Equals(st.Debrid, "realdebrid", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                    if (parts.Count > root + 1) dir = Path.Combine(new[] { baseDir }.Concat(parts.Skip(root).Take(parts.Count - root - 1)).ToArray());
                }
                var kid = new DlItem
                {
                    Id = DlItem.NewId() + i.ToString("x"), Kind = "file", Url = url, Name = name, Dir = dir, Size = size, Group = group.Length > 0 ? group : "",
                    Parent = job.Id, Source = job.Source, Referer = referer, NoSort = job.NoSort, Temp = job.Temp, Priority = job.Priority, Next = job.Next, UnzipPick = job.UnzipPick, ConvertTo = job.ConvertTo, Cookie = isGallery && SiteCookies.Allowed(job.Url, url) ? job.Cookie : "", Agent = job.Agent, Added = DateTime.UtcNow, NoPrograms = job.NoPrograms,
                };
                if (froms != null && i < froms.Count) kid.Remote = froms[i];
                if (kid.Cookie.Length > 0 && i % 10 == 9) Renew(job.Id);   // asking where each one leads takes a while
                try { kid.Gid = AriaAdd(kid, false, null, stayed); kid.State = "waiting"; }
                catch (Exception ex) { kid.State = "error"; kid.Error = "aria2 couldn't take it: " + ex.Message; }
                kids.Add(kid);
            }
            Aria2.SaveSoon();
            if (!Finish(job.Id, it => it.State = "gone", kids))
            {
                // cancelled while its files were handed over: take them back out of aria2 so nothing downloads unseen
                foreach (var k in kids.Where(k => k.Gid.Length > 0)) TryAria("aria2.forceRemove", k.Gid);
            }
        }

        // the page's cookies only go to the page's own site (a gallery's pictures can sit on any host)
        internal static bool SameSite(string a, string b) 
        {
            string x = SiteName(a);
            if (x.Length == 0 || x != SiteName(b)) return false;
            // two people's pages on one host are two sites
            return !SharedHosts.Contains(x) || new Uri(a.Trim()).Host.Equals(new Uri(b.Trim()).Host, StringComparison.OrdinalIgnoreCase);
        }
        static readonly HashSet<string> SharedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "github.io", "gitlab.io", "pages.dev", "workers.dev", "netlify.app", "vercel.app", "web.app", "firebaseapp.com", "herokuapp.com", "blogspot.com", "amazonaws.com", "cloudfront.net", "azurewebsites.net", "windows.net", "onrender.com", "fly.dev", "surge.sh", "neocities.org", "glitch.me", "b-cdn.net", "r2.dev" };

        // ------------------------------------------------------------ the sorter's question: is Refill still downloading this?
        static List<DlItem> unfinishedCache = new List<DlItem>();
        static DateTime unfinishedAt;
        static readonly object unfinishedGate = new object();

        // a file aria2 is still writing ("<file>.aria2" beside it, or a torrent's "<folder>.aria2"), a folder with one inside,
        // or a folder Refill is about to fill (a TorBox / Real-Debrid pack that hasn't started yet)
        // the Quick Download window's "Sort it when done" was off for it
        public static bool IsKept(string path) => DlKeep.Has(path);

        public static bool IsUnfinished(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                if (File.Exists(path + ".aria2")) return true;
                if (Path.GetFileName(path.TrimEnd('\\', '/')).StartsWith(Unpack.TempPrefix, StringComparison.OrdinalIgnoreCase)) return true;
                List<DlItem> live;
                lock (unfinishedGate)
                {
                    if (DateTime.UtcNow - unfinishedAt > TimeSpan.FromSeconds(3)) { unfinishedCache = DlStore.Load().Where(x => x.Unfinished).ToList(); unfinishedAt = DateTime.UtcNow; }
                    live = unfinishedCache;
                }
                if (live.Count == 0) return false;
                string full = Paths.Full(path);
                foreach (var it in live)
                {
                    if (it.Path.Length > 0 && (Paths.Same(it.Path, full) || Paths.Under(it.Path, full))) return true;
                    if (it.Path.Length > 0 && ArchiveSet.Same(it.Path, full)) return true;   // the other parts of a split archive stay together
                    if (it.Dir.Length > 0 && (Paths.Same(it.Dir, full) || Paths.Under(it.Dir, full))) return true;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        // ------------------------------------------------------------ for the window and Claude
        public static string Describe(DlItem it)
        {
            string d = DescribeCore(it);
            if (it.State == "paused" && it.StartAt != DateTime.MinValue) d = it.Gid.Length == 0 && (it.Error.Length > 0 || it.Tries > 0) ? (it.Error.Length > 0 ? it.Error + " " : "") + TryingIn(it.StartAt, DateTime.UtcNow) + "." : "Starts at " + it.StartAt.ToLocalTime().ToString("HH:mm") + " · " + d;
            // a download Refill took over from the service says so while it runs
            if (it.Note.Length > 0 && (it.State == "waiting" || it.State == "active" || it.State == "paused")) d = it.Note + " · " + d;
            return d;
        }

        static string DescribeCore(DlItem it)
        {
            string Size(long b) => Fmt.Bytes(b);
            if (OsuQueue.Waits(it)) return "In the queue, not downloading yet";
            if (it.Kind == "osu" && it.State != "error" && it.State != "paused")
                return it.Note.Length > 0 ? it.Note : it.State == "active" ? "Starting…" : OsuQueue.IsRender(it) ? "Waiting to render" : "Waiting";
            switch (it.State)
            {
                case "place": return it.To.Length > 0 || !Asking(it) ? "Finished, putting it in its folder" : "Finished, pick its folder in the small window";
                case "job":
                    if (it.Kind == "gallery") return "Looking for pictures…";
                    return (it.Job == "wait" || it.Remote.Length > 0
                        ? it.Source + " is fetching it" + (it.JobPct >= 0 ? " · " + it.JobPct + "%" : "") + (it.Size > 0 ? " · " + Size(it.Size) : "")
                        : "Sending to " + it.Source + "…");
                case "active":
                    if (it.Kind == "video")
                    {
                        string vleft = it.Eta >= 0 ? " · " + Fmt.Left(it.Eta) : "";
                        if (it.Size <= 0 && it.Have <= 0) return "Getting the video…";
                        return (it.Size > 0 ? (int)(it.Fraction * 100) + "% · " + Size(it.Have) + " of " + Size(it.Size) : Size(it.Have)) + (it.Speed > 0 ? " · " + Size(it.Speed) + "/s" : "") + vleft;
                    }
                    string left = it.Speed > 0 && it.Size > it.Have ? " · " + Fmt.Left((it.Size - it.Have) / Math.Max(1, it.Speed)) : "";
                    return (it.Size > 0 ? (int)(it.Fraction * 100) + "% · " + Size(it.Have) + " of " + Size(it.Size) : Size(it.Have)) + (it.Speed > 0 ? " · " + Size(it.Speed) + "/s" : "") + left;
                case "waiting": return (it.Held ? "Waiting for the others" : "Waiting") + (it.Size > 0 ? " · " + Size(it.Size) : "");
                case "paused":
                    if (it.Pick) return "Pick which files to get" + (it.Size > 0 ? " · " + Size(it.Size) + " in all" : "");
                    return "Paused" + (it.Size > 0 ? " · " + (int)(it.Fraction * 100) + "% of " + Size(it.Size) : "");
                case "done":
                    if (it.Kind == "qbit") return "Sent to qBittorrent";
                    string un = it.Unzip == "wait" ? " · Waiting to unpack" : it.Unzip == "busy" ? " · Unpacking…" : it.Unzip == "done" ? " · Unpacked" : it.Unzip == "recycled" ? " · Unpacked, the archive is in the Recycle Bin" : it.Unzip.Length > 0 ? " · Couldn't unpack: " + it.Unzip : "";
                    return "Done" + (it.Size > 0 ? " · " + Size(it.Size) : "") + un;
                case "error": return it.Error.Length > 0 ? it.Error : "Failed";
                default: return it.State;
            }
        }
    }

    static class Fmt
    {
        public static string Bytes(long b)
        {
            if (b < 1024) return b + " B";
            if (b < 1024L * 1024) return (b / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
            if (b < 1024L * 1024 * 1024) return (b / 1048576.0).ToString(b < 10L * 1048576 ? "0.0" : "0", CultureInfo.InvariantCulture) + " MB";
            return (b / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        public static string Left(long seconds)
        {
            if (seconds < 60) return "under a minute left";
            if (seconds < 3600) { long m = (seconds + 30) / 60; return m + (m == 1 ? " minute left" : " minutes left"); }
            long h = seconds / 3600, mm = (seconds % 3600) / 60;
            return h + " h " + mm + " min left";
        }

        public static string Speed(int kb) => kb <= 0 ? "No limit" : kb >= 1024 ? (kb / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB/s" : kb + " KB/s";
    }
}
