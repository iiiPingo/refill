using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Refill
{
    // The video qualities Refill offers. "best" and the heights go to MP4; "mp3" is audio only.
    static class VideoQ
    {
        public static readonly string[] Ids = { "best", "1080", "720", "480", "mp3" };
        public static string Label(string id)
        {
            switch (id) { case "best": return "Best"; case "1080": return "1080p"; case "720": return "720p"; case "480": return "480p"; case "mp3": return "Audio only (MP3)"; }
            return "Best";
        }
        public static string Norm(string id) => Ids.Contains(id ?? "") ? id : "best";
        public static int Height(string id) => int.TryParse(id, out int h) ? h : 0;
    }

    // One thing a page offers: a video, a picture or a sound.
    sealed class VideoItem
    {
        public string Title = "", Url = "", Ext = "";
        public double Seconds;
        public bool Picture;                       // a still image (a post's photo), not a video
        public int Index;                          // its place in a post or playlist (1-based), 0 = the page itself
        public List<VideoFormat> Formats = new List<VideoFormat>();
        public string Label => (Picture ? "Picture" : "Video") + (Index > 0 ? " " + Index : "") + (Title.Length > 0 ? ": " + Short(Title, 46) : "") + (Seconds > 0 ? " (" + Clock(Seconds) + ")" : "");
        public int MaxHeight => Formats.Count == 0 ? 0 : Formats.Max(f => f.Height);

        public static string Clock(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00"); }
        static string Short(string t, int n) => t.Length <= n ? t : t.Substring(0, n - 1).TrimEnd() + "…";

        // the size a quality would come to, from the page's own numbers; -1 when it doesn't say
        public long SizeFor(string quality)
        {
            quality = VideoQ.Norm(quality);
            var audio = Formats.Where(f => f.Audio && !f.Video).OrderByDescending(f => f.Bitrate).FirstOrDefault() ?? Formats.Where(f => f.Audio).OrderByDescending(f => f.Bitrate).FirstOrDefault();
            if (quality == "mp3") return audio != null && audio.Size > 0 ? audio.Size : -1;
            int cap = VideoQ.Height(quality);
            var vids = Formats.Where(f => f.Video && f.Height > 0 && (cap == 0 || f.Height <= cap)).ToList();
            if (vids.Count == 0) vids = Formats.Where(f => f.Video).ToList();
            var v = vids.OrderByDescending(f => f.Height).ThenByDescending(f => f.Bitrate).FirstOrDefault();
            if (v == null || v.Size <= 0) return -1;
            long total = v.Size;
            if (!v.Audio && audio != null && audio.Size > 0) total += audio.Size;
            return total;
        }
    }

    sealed class VideoFormat { public int Height; public bool Video, Audio, Drm; public long Size; public double Bitrate; }

    // What asking the page found.
    sealed class VideoInfo
    {
        public const string None = "none", Single = "single", Multi = "multi", Playlist = "playlist", SignIn = "signin", Drm = "drm", Error = "error";
        public string Status = None, Title = "", Message = "";
        public List<VideoItem> Items = new List<VideoItem>();
        public bool Found => Status == Single || Status == Multi || Status == Playlist;
        public bool Failed => !Found;
    }

    sealed class VideoProgress { public string Status = ""; public long Have, Total, Speed, Eta = -1; }

    // yt-dlp, the program that knows video sites. Refill asks it what a page has (--dump-single-json), then downloads with it.
    // Everything that touches the program goes through Proc (the shared helper runner) so a stuck run is stopped with the rest.
    static class VideoGrab
    {
        public const string Tag = "[refill]";

        public static string Exe => EnginePacks.Find(Eng.YtDlp);
        public static bool Ready => Exe != null;

        // ------------------------------------------------------------ asking the page
        // a link, and what the browser extension knows about it (cookies, page, browser), all optional
        public sealed class Auth { public string Cookie = "", Referer = "", Agent = ""; public bool Any => Cookie.Length > 0 || Referer.Length > 0 || Agent.Length > 0; }

        public static VideoInfo Probe(string url, Auth auth, CancellationToken ct, int timeoutMs = 30000)
        {
            string exe = Exe;
            if (exe == null) return new VideoInfo { Status = VideoInfo.Error, Message = "Video sites isn't installed yet." };
            string ck = null;
            try
            {
                var a = new List<string> { "--simulate", "--dump-single-json", "--no-warnings", "--no-colors", "--encoding", "utf-8", "--no-playlist", "--flat-playlist", "--playlist-end", "200", "--socket-timeout", "15" };
                ck = AuthArgs(a, auth, url);
                a.Add("--"); a.Add(url);
                var r = Proc.Run(exe, Join(a), ct, null, timeoutMs, null, null, 25);
                var info = Parse(r.Out, r.Err, r.Exit, url);
                return info;
            }
            catch (OperationCanceledException) { throw; }
            catch (ConvertError ex) { return new VideoInfo { Status = VideoInfo.Error, Message = "Couldn't check the page for a video. " + ex.Message }; }
            finally { DeleteQuiet(ck); }
        }

        // turns yt-dlp's answer into what the menu needs. Pure text in, so the tests feed it saved samples.
        public static VideoInfo Parse(string json, string err, int exit, string url)
        {
            string host = Downloads.HostOf(url);
            if (MiniJson.Parse(Between(json)) is Dictionary<string, object> o && o.Count > 0)
            {
                var entries = o.TryGetValue("entries", out var e) ? (e as List<object>)?.OfType<Dictionary<string, object>>().ToList() : null;
                string title = Str(o, "title");
                if (entries != null || Str(o, "_type") == "playlist")
                {
                    var items = new List<VideoItem>();
                    int n = 0;
                    foreach (var en in entries ?? new List<Dictionary<string, object>>())
                    {
                        n++;
                        var it = Item(en, url); it.Index = n;
                        if (it.Url.Length == 0) it.Url = url;
                        items.Add(it);
                    }
                    if (items.Count == 0) return new VideoInfo { Status = VideoInfo.None, Title = title, Message = Explain(err, host, true) };
                    var media = items.Where(i => !i.Picture).ToList();
                    if (media.Count == 0 && items.All(i => i.Picture)) return new VideoInfo { Status = VideoInfo.None, Title = title, Items = items, Message = "This post has no video." };
                    // a post with a few videos lists them one by one; a real playlist or channel asks before queueing many
                    string kind = (Str(o, "extractor_key") + " " + Str(o, "webpage_url_basename")).ToLowerInvariant();
                    bool big = items.Count > 6 || kind.Contains("playlist") || kind.Contains("tab") || kind.Contains("channel") || kind.Contains("user") || kind.Contains("album");
                    if (items.Count == 1) return new VideoInfo { Status = VideoInfo.Single, Title = title, Items = items };
                    return new VideoInfo { Status = big ? VideoInfo.Playlist : VideoInfo.Multi, Title = title, Items = items };
                }
                var single = Item(o, url);
                if (single.Url.Length == 0) single.Url = url;
                if (single.Formats.Count > 0 && single.Formats.All(f => f.Drm)) return new VideoInfo { Status = VideoInfo.Drm, Title = title, Message = Explain("DRM", host, false) };
                if (single.Picture) return new VideoInfo { Status = VideoInfo.None, Title = title, Items = new List<VideoItem> { single }, Message = "This post has no video." };
                return new VideoInfo { Status = VideoInfo.Single, Title = title, Items = new List<VideoItem> { single } };
            }
            string why = Explain(err, host, false);
            string low = (err ?? "").ToLowerInvariant();
            string status = low.Contains("drm") ? VideoInfo.Drm : NeedsSignIn(low) ? VideoInfo.SignIn : IsNoVideo(low) ? VideoInfo.None : VideoInfo.Error;
            return new VideoInfo { Status = status, Message = why };
        }

        static string Between(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "";
            int a = json.IndexOf('{'), b = json.LastIndexOf('}');
            return a >= 0 && b > a ? json.Substring(a, b - a + 1) : "";
        }

        static readonly HashSet<string> PictureExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "webp", "gif", "bmp", "heic" };

        static VideoItem Item(Dictionary<string, object> o, string pageUrl)
        {
            var it = new VideoItem { Title = Str(o, "title"), Ext = Str(o, "ext"), Seconds = Num(o, "duration") };
            it.Url = Str(o, "webpage_url"); if (it.Url.Length == 0) it.Url = Str(o, "url");
            if (!Downloads.IsWebLink(it.Url)) it.Url = "";
            if (o.TryGetValue("formats", out var f) && f is List<object> fl)
                foreach (var x in fl.OfType<Dictionary<string, object>>())
                {
                    string vc = Str(x, "vcodec"), ac = Str(x, "acodec");
                    bool video = vc.Length > 0 && vc != "none" || vc.Length == 0 && Num(x, "height") > 0;
                    bool audio = ac.Length > 0 && ac != "none" || ac.Length == 0 && !video;
                    string note = Str(x, "format_note");
                    if (Str(x, "ext") == "mhtml" || note == "storyboard") continue;
                    it.Formats.Add(new VideoFormat
                    {
                        Height = (int)Num(x, "height"), Video = video, Audio = audio, Drm = Bool(x, "has_drm") || Str(x, "has_drm") == "True",
                        Size = (long)(Num(x, "filesize") > 0 ? Num(x, "filesize") : Num(x, "filesize_approx")), Bitrate = Num(x, "tbr"),
                    });
                }
            // a still picture: an image ending and nothing to play
            it.Picture = PictureExt.Contains(it.Ext) && !it.Formats.Any(x => x.Video && x.Height > 0);
            return it;
        }

        static string Str(Dictionary<string, object> o, string k) { if (o != null && o.TryGetValue(k, out var v) && v != null && !(v is Dictionary<string, object>) && !(v is List<object>)) return Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""; return ""; }
        static double Num(Dictionary<string, object> o, string k) { if (o != null && o.TryGetValue(k, out var v) && v != null) { try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch (Exception hid) { Log.Hidden(hid); } } return 0; }
        static bool Bool(Dictionary<string, object> o, string k) => o != null && o.TryGetValue(k, out var v) && v is bool b && b;

        // ------------------------------------------------------------ plain-language errors
        static bool NeedsSignIn(string low) =>
            low.Contains("sign in") || low.Contains("log in") || low.Contains("login") || low.Contains("private video") || low.Contains("members-only") || low.Contains("members only")
            || low.Contains("authentication") || low.Contains("--cookies") || low.Contains("age-restricted") || low.Contains("confirm your age") || low.Contains("not a bot") || low.Contains("requires an account") || low.Contains("protected tweet") || low.Contains("nsfw");
        static bool IsNoVideo(string low) =>
            low.Contains("no video") || low.Contains("unsupported url") || low.Contains("no media") || low.Contains("no formats") || low.Contains("there is no video") || low.Contains("does not contain any video") || low.Contains("no video formats");

        // yt-dlp's last words, turned into what happened and what to do. The raw text goes to the log, never the screen.
        public static string Explain(string err, string host, bool multi)
        {
            string low = (err ?? "").ToLowerInvariant();
            host = string.IsNullOrEmpty(host) ? "That site" : host;
            if (low.Contains("drm")) return "This video is protected (DRM) and can't be saved.";
            if (NeedsSignIn(low)) return host + " wants you signed in. Use the browser extension, so Refill can use your sign-in.";
            if (IsNoVideo(low) || multi) return "This post has no video.";
            if (low.Contains("429") || low.Contains("too many requests") || low.Contains("rate-limit") || low.Contains("rate limit")) return host + " is asking Refill to slow down. Try again in a few minutes.";
            if (low.Contains("geo") && low.Contains("restrict") || low.Contains("not available in your country")) return "This video isn't available in your country.";
            if (low.Contains("video unavailable") || low.Contains("has been removed") || low.Contains("is no longer available") || low.Contains("404") || low.Contains("not found")) return "This video isn't there any more.";
            if (low.Contains("unable to download webpage") || low.Contains("timed out") || low.Contains("getaddrinfo") || low.Contains("connection") || low.Contains("unreachable") || low.Contains("failed to resolve")) return "Couldn't reach " + host + "." + Downloads.ThenRetry;
            if (low.Contains("no space left") || low.Contains("disk full")) return "The drive is full, so the video couldn't be saved. Free some space, then try again.";
            if (low.Contains("ffmpeg") && (low.Contains("not found") || low.Contains("not installed") || low.Contains("ffprobe"))) return "Needs the Media engine to put the video and sound together.";
            string last = (err ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).LastOrDefault() ?? "";
            if (last.Length > 0) Log.Write("yt-dlp said: " + (last.Length > 300 ? last.Substring(0, 300) : last));
            return "Couldn't get a video from " + host + ". The page may not have one, or the site changed. Try Update in Settings > Convert & Engines.";
        }

        // ------------------------------------------------------------ the download run
        public static string Join(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

        // one argument for the Windows command line
        public static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new StringBuilder("\""); int bs = 0;
            foreach (char c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0; sb.Append(c);
            }
            sb.Append('\\', bs * 2); sb.Append('"');
            return sb.ToString();
        }

        // a title made safe as a file name and for a yt-dlp output template (% doubled); "" when nothing is left
        public static string SafeName(string title)
        {
            string n = Downloads.CleanName(title);
            if (n.Length > 120) n = n.Substring(0, 120).TrimEnd('.', ' ');
            return n;
        }

        // the cookies, referer and browser the extension handed over. The cookies go to a private file (its path is the only
        // thing on the command line; the file is deleted when the run ends). Returns that file's path, or null.
        static string AuthArgs(List<string> a, Auth auth, string url)
        {
            if (auth == null) return null;
            if (auth.Referer.Length > 0) { a.Add("--referer"); a.Add(auth.Referer); }
            if (auth.Agent.Length > 0) { a.Add("--user-agent"); a.Add(auth.Agent); }
            if (auth.Cookie.Length == 0) return null;
            string f = WriteCookies(auth.Cookie, url);
            if (f != null) { a.Add("--cookies"); a.Add(f); }
            return f;
        }

        // "a=1; b=2" for a site, as the Netscape cookies.txt file yt-dlp reads
        public static string WriteCookies(string header, string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
                string host = u.Host.ToLowerInvariant();
                string dom = host.StartsWith("www.") ? host.Substring(3) : "." + host;
                long exp = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds();
                string secure = u.Scheme == "https" ? "TRUE" : "FALSE";   // TRUE: never sent over plain http
                var sb = new StringBuilder("# Netscape HTTP Cookie File\n");
                foreach (var part in header.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    string name = part.Substring(0, eq).Trim(), val = part.Substring(eq + 1).Trim();
                    if (name.Length == 0 || name.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0 || val.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0) continue;
                    sb.Append(dom).Append("\tTRUE\t/\t").Append(secure).Append('\t').Append(exp.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(name).Append('\t').Append(val).Append('\n');
                }
                string path = Path.Combine(Path.GetTempPath(), CookiePrefix + Guid.NewGuid().ToString("N").Substring(0, 10) + ".txt");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                return path;
            }
            catch (Exception ex) { Log.Write("cookie file: " + ex.GetType().Name); return null; }
        }

        public const string CookiePrefix = "refill-ck-";
        public static void DeleteQuiet(string path) { if (path == null) return; try { File.Delete(path); } catch (Exception hid) { Log.Hidden(hid); } }

        // a run that was cut off by a crash leaves its cookie file behind: gone after a day
        public static void SweepCookies()
        {
            try { foreach (var f in Directory.GetFiles(Path.GetTempPath(), CookiePrefix + "*.txt")) if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(6)) DeleteQuiet(f); }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // the download itself. tmp is this item's own folder; the finished file is moved out of it by the queue.
        public static List<string> BuildArgs(DlItem it, string ffmpegDir, string tmp, string cookieFile, bool extras = true)
        {
            string q = VideoQ.Norm(it.Quality);
            var a = new List<string>
            {
                "--newline", "--no-colors", "--progress", "--no-simulate", "--encoding", "utf-8",
                "-P", tmp, "-c",
                "--concurrent-fragments", "8", "--retries", "10", "--fragment-retries", "10", "--socket-timeout", "30",
                "--no-mtime",
                "--progress-template", "download:" + Tag + "%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s",
                "--print", "before_dl:[title]%(title)s",
                "--print", "after_move:[file]%(filepath)s",
            };
            if (!string.IsNullOrEmpty(ffmpegDir)) { a.Add("--ffmpeg-location"); a.Add(ffmpegDir); }
            if (q == "mp3") a.AddRange(new[] { "-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0" });
            else
            {
                string res = q == "best" ? "res" : "res:" + q;
                a.AddRange(new[] { "-f", "bv*+ba/b", "-S", res + ",fps,vcodec:h264,acodec:aac", "--merge-output-format", "mp4", "--remux-video", "mp4" });
            }
            // the title, the author and the cover go into the file, as Pour does (and a video's chapters)
            if (extras && !string.IsNullOrEmpty(ffmpegDir))
            {
                a.AddRange(new[] { "--embed-metadata", "--embed-thumbnail" });
                if (q != "mp3") a.Add("--embed-chapters");
            }
            if (!string.IsNullOrEmpty(it.Referer)) { a.Add("--referer"); a.Add(it.Referer); }
            if (!string.IsNullOrEmpty(it.Agent)) { a.Add("--user-agent"); a.Add(it.Agent); }
            if (!string.IsNullOrEmpty(cookieFile)) { a.Add("--cookies"); a.Add(cookieFile); }
            if (it.Index > 0) { a.Add("--yes-playlist"); a.Add("--playlist-items"); a.Add(it.Index.ToString(CultureInfo.InvariantCulture)); }
            else a.Add("--no-playlist");
            a.Add("-o"); a.Add("%(title).150B.%(ext)s");
            a.Add("--"); a.Add(it.Url);
            return a;
        }

        static readonly Regex numRx = new Regex(@"^-?\d+(\.\d+)?$");
        static long L(string s) => numRx.IsMatch(s ?? "") ? (long)double.Parse(s, CultureInfo.InvariantCulture) : 0;

        // "[refill]downloading|1048576|5242880|NA|2097152.0|3" -> progress; null for any other line
        public static VideoProgress ParseProgress(string line)
        {
            if (line == null || !line.StartsWith(Tag, StringComparison.Ordinal)) return null;
            var p = line.Substring(Tag.Length).Split('|');
            if (p.Length < 6) return null;
            long total = L(p[2]); if (total <= 0) total = L(p[3]);
            return new VideoProgress { Status = p[0], Have = L(p[1]), Total = total, Speed = L(p[4]), Eta = numRx.IsMatch(p[5]) ? L(p[5]) : -1 };
        }

        // ------------------------------------------------------------ keeping the program current
        // yt-dlp checks and replaces itself ("-U"); only Refill's own copy is touched, never Pour's
        public static string UpdateSelf(CancellationToken ct)
        {
            string own = EnginePacks.Installed(EnginePacks.Get("video"));
            if (own == null) return "Refill's own copy of Video sites isn't installed.";
            try
            {
                var r = Proc.Run(own, "-U --no-colors", ct, null, 180000, null, null, 90);
                string text = (r.Out + "\n" + r.Err).ToLowerInvariant();
                if (text.Contains("up to date") || text.Contains("is the latest")) return "Video sites is already the newest version.";
                if (r.Exit == 0 && (text.Contains("updated") || text.Contains("updating"))) return "Video sites updated.";
                Log.Write("yt-dlp -U: " + (r.Out + r.Err).Trim().Replace("\n", " | "));
                return "Couldn't update Video sites just now. Try again later.";
            }
            catch (ConvertError ex) { return ex.Message; }
        }
    }
}
