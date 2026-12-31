using System;
using System.Threading;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Refill
{
    // Refill.exe --mcp: a small Model Context Protocol server over stdin/stdout, so Claude Desktop can add downloads and check on
    // them. It works on the same queue as the window and the watcher; nothing else of Refill's (moves, Undo, settings) is exposed.
    static class Mcp
    {
        public const string Proto = "2025-06-18";
        // the versions this server really speaks; any other request gets the newest one (the client then decides), never an echo
        public static readonly string[] Protos = { "2025-06-18", "2025-03-26", "2024-11-05" };

        public static string ConfigSnippet(string exe) =>
            "{\n  \"mcpServers\": {\n    \"refill\": {\n      \"command\": " + JsonOut.Str(exe) + ",\n      \"args\": [\"--mcp\"]\n    }\n  }\n}\n";

        // "Refill.exe --exit" can't reach a program without a window, so it leaves a note that this one looks for
        static string ExitNote => Path.Combine(Paths.DataDir, "exit.txt");
        public static void AskToExit()
        {
            try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(ExitNote, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)); }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        internal static bool ExitAsked(DateTime since)
        {
            try { return File.Exists(ExitNote) && long.TryParse(File.ReadAllText(ExitNote), out long t) && t > since.Ticks; }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public static int Run()
        {
            var started = DateTime.UtcNow;
            new Thread(() => { while (!ExitAsked(started)) Thread.Sleep(1000); Environment.Exit(0); }) { IsBackground = true }.Start();
            ClaudeLink.Note();   // Settings says it works, no longer "restart Claude"
            var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            string line;
            while ((line = input.ReadLine()) != null)
            {
                if (line.Trim().Length == 0) continue;
                string reply;
                try { reply = Handle(line); }
                catch (Exception ex) { Log.Crash(ex); reply = null; }
                if (reply != null) output.WriteLine(reply);
            }
            return 0;
        }

        static string Reply(object id, object result) => JsonOut.Write(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });
        static string Error(object id, int code, string msg) => JsonOut.Write(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new Dictionary<string, object> { ["code"] = code, ["message"] = msg } });

        // one JSON-RPC message in, the answer out (null for a notification)
        public static string Handle(string line)
        {
            if (!(MiniJson.Parse(line) is Dictionary<string, object> msg)) return Error(null, -32700, "Parse error");
            msg.TryGetValue("id", out object id);
            string method = MiniJson.Str(msg, "method") ?? "";
            var prms = MiniJson.Obj(msg, "params") ?? new Dictionary<string, object>();
            if (id == null) return null;   // notifications (initialized, cancelled) need no answer
            switch (method)
            {
                case "initialize":
                    string want = MiniJson.Str(prms, "protocolVersion");
                    return Reply(id, new Dictionary<string, object>
                    {
                        ["protocolVersion"] = Protos.Contains(want ?? "") ? want : Proto,
                        ["capabilities"] = new Dictionary<string, object> { ["tools"] = new Dictionary<string, object>() },
                        ["serverInfo"] = new Dictionary<string, object> { ["name"] = "refill", ["version"] = Version() },
                        ["instructions"] = "Refill is the user's download manager on Windows. Use download for files, magnets and pages, list_downloads to check progress. Finished files land in the user's Downloads folder and Refill sorts them.",
                    });
                case "ping": return Reply(id, new Dictionary<string, object>());
                case "tools/list": return Reply(id, new Dictionary<string, object> { ["tools"] = Tools() });
                case "tools/call":
                    string name = MiniJson.Str(prms, "name") ?? "";
                    var args = MiniJson.Obj(prms, "arguments") ?? new Dictionary<string, object>();
                    string text; bool isError = false;
                    try { text = Call(name, args, out isError); }
                    catch (Exception ex) { text = ex.Message; isError = true; }
                    return Reply(id, new Dictionary<string, object>
                    {
                        ["content"] = new List<object> { new Dictionary<string, object> { ["type"] = "text", ["text"] = text } },
                        ["isError"] = isError,
                    });
                default: return Error(id, -32601, "Method not found: " + method);
            }
        }

        static string Version() { try { return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } catch { return "1"; } }

        static Dictionary<string, object> Prop(string type, string desc, params string[] choices)
        {
            var d = new Dictionary<string, object> { ["type"] = type, ["description"] = desc };
            if (choices.Length > 0) d["enum"] = choices.ToList<object>();
            return d;
        }

        static Dictionary<string, object> Tool(string name, string desc, Dictionary<string, object> props, params string[] required) => new Dictionary<string, object>
        {
            ["name"] = name, ["description"] = desc,
            ["inputSchema"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = props, ["required"] = required.ToList<object>() },
        };

        static List<object> Tools() => new List<object>
        {
            Tool("download", "Download a file, magnet link or .torrent with Refill. A video page (YouTube and the like) downloads the video itself with yt-dlp, which the user installs in Refill. Any other web page is not a file and is refused. With TorBox or Real-Debrid set up in Refill, magnets and file-host links go through that service; without one, a magnet downloads peer to peer on this PC. Returns the download's id.",
                new Dictionary<string, object>
                {
                    ["url"] = Prop("string", "The link: https://…, ftp://…, magnet:?… or a .torrent file path."),
                    ["name"] = Prop("string", "Optional file name to save as."),
                    ["quality"] = Prop("string", "For a video page only: best (default), 1080, 720, 480 or mp3 (audio only).", "best", "1080", "720", "480", "mp3"),
                    ["folder"] = Prop("string", "Optional folder to save into, inside the user's Downloads or Refill folders. Default: the download folder (where Refill sorts from). Programs and scripts are refused."),
                }, "url"),
            Tool("download_images", "Download every picture on a web page (a gallery, a Reddit post) into Refill's Gallery.",
                new Dictionary<string, object> { ["url"] = Prop("string", "The page's link.") }, "url"),
            Tool("list_downloads", "List Refill's downloads with their progress, speed and errors (newest first).",
                new Dictionary<string, object> { ["state"] = Prop("string", "Only these: all (default), going, finished, failed.", "all", "going", "finished", "failed") }),
            Tool("pause_download", "Pause one download by id, or all of them with id \"all\".", new Dictionary<string, object> { ["id"] = Prop("string", "The download's id, or \"all\".") }, "id"),
            Tool("resume_download", "Resume one paused download by id, or all of them with id \"all\".", new Dictionary<string, object> { ["id"] = Prop("string", "The download's id, or \"all\".") }, "id"),
            Tool("retry_download", "Try a failed download again.", new Dictionary<string, object> { ["id"] = Prop("string", "The download's id.") }, "id"),
            Tool("cancel_download", "Stop a download, remove it from the list and delete its unfinished file. Finished files are kept.", new Dictionary<string, object> { ["id"] = Prop("string", "The download's id.") }, "id"),
        };

        // asked for the headers only: a page answers text/html with no file name of its own. null: it leads to this PC or the home network
        internal static bool? IsWebPage(Settings st, DlRequest r)
        {
            string url = (r.Url ?? "").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
            if (!Downloads.IsTorrent(url) && QuickDl.Route(st, r).Length > 0) return false;   // the debrid service makes a file of a file-host page
            foreach (var method in new[] { "HEAD", "GET" })
                try
                {
                    using (var res = ClaudeGuard.Ask(u, method, out var req))
                    {
                        if (res == null) return null;
                        bool page = !Downloads.IsTorrent(url) && (res.ContentType ?? "").StartsWith("text/html", StringComparison.OrdinalIgnoreCase) && (res.Headers["Content-Disposition"] ?? "").Length == 0;
                        req.Abort();
                        return page;
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }   // some sites refuse HEAD: asked again; no answer at all is left to the download
            return false;
        }

        static string Call(string name, Dictionary<string, object> a, out bool isError)
        {
            isError = false;
            var st = Settings.Load();
            string id = MiniJson.Str(a, "id") ?? "";
            string Done(string err, string ok) { Native.TellChanged(); return err ?? ok; }   // an open Refill shows it at once
            switch (name)
            {
                case "download":
                case "download_images":
                {
                    string url = MiniJson.Str(a, "url") ?? "";
                    string refused = ClaudeGuard.LinkRefused(st, url);
                    if (refused != null) { isError = true; return refused; }
                    if (!Aria2.Installed) { isError = true; return "aria2 isn't installed yet. Ask the user to open Refill > Downloads and click Install aria2."; }
                    string folder = (MiniJson.Str(a, "folder") ?? "").Trim();
                    // a relative folder would land in two places (this process's folder and aria2's), so only full paths
                    if (folder.Length > 0 && !(Path.IsPathRooted(folder) && folder.Length > 2 && folder[1] == ':')) { isError = true; return "folder must be a full path on this PC, like C:\\Users\\you\\Downloads."; }
                    if (folder.Length > 0 && !ClaudeGuard.FolderAllowed(st, folder)) { isError = true; return "Refill only lets Claude save inside the download folder (" + st.DownloadDir + ") or the Refill folders. Leave folder out to use the download folder."; }
                    var req = new DlRequest { Url = url, Name = MiniJson.Str(a, "name") ?? "", Dir = folder, Source = "Claude", Mode = name == "download_images" ? "gallery" : "auto", NoPrograms = true };
                    if (req.Mode == "auto" && LocalApi.IsVideoPage(url))
                    {
                        if (!VideoGrab.Ready) { isError = true; return "That is a video page, and yt-dlp isn't installed. Ask the user to install it in Refill > Settings > Convert & Engines."; }
                        req.Mode = "video"; req.Quality = MiniJson.Str(a, "quality") ?? "";
                    }
                    else if (req.Mode == "auto" && IsWebPage(st, req) is var page && page != false)
                    {
                        isError = true; return page == null ? ClaudeGuard.HomeText : "That link is a web page, not a file, so nothing was downloaded. Give the file's own link, or use download_images for the pictures on a page.";
                    }
                    // the watcher first, so aria2 belongs to it and keeps going when Claude closes
                    if (!Watcher.Running())   // before Setup too: it only looks after downloads then
                    {
                        Watcher.EnsureRunning();
                        for (int w = 0; w < 30 && !Watcher.Running(); w++) System.Threading.Thread.Sleep(100);
                    }
                    var res = Downloads.Add(st, req);
                    if (res.Error != null) { isError = true; return res.Error; }
                    Native.TellChanged();
                    if (res.Duplicate) return "Already downloading: " + res.Item.Name + " (id " + res.Item.Id + ").";
                    return "Added " + (res.Item.Name.Length > 0 ? res.Item.Name : url) + " (id " + res.Item.Id + "). " + (res.Note ?? "") + " It saves to " + res.Item.Dir + ".";
                }
                case "list_downloads":
                {
                    if (!Watcher.Running()) { var l0 = Downloads.Refresh(st, true, out _, out _); if (l0.Any(x => x.State == "job")) Downloads.Pump(st); }
                    var list = Downloads.Refresh(st, false, out _, out _);
                    string want = MiniJson.Str(a, "state") ?? "all";
                    var pick = list.Where(x => want == "going" ? x.Unfinished : want == "finished" ? x.State == "done" && x.Kind != "qbit" : want == "failed" ? x.State == "error" : true)
                                   .OrderByDescending(x => x.Added).Take(40).ToList();
                    if (pick.Count == 0) return "No downloads" + (want == "all" ? "." : " in that state.");
                    var sb = new StringBuilder();
                    foreach (var x in pick)
                        sb.Append(x.Id).Append(" | ").Append(x.Name.Length > 0 ? x.Name : x.Url).Append(" | ").Append(x.State).Append(" | ").Append(Downloads.Describe(x))
                          .Append(x.State == "done" && x.Path.Length > 0 ? " | " + x.Path : "").Append('\n');
                    return sb.ToString().TrimEnd();
                }
                case "pause_download": { string no = id == "all" ? Downloads.PauseAll() : Downloads.Pause(id); isError = no != null; return Done(no, "Paused."); }
                case "resume_download": { string no = id == "all" ? Downloads.ResumeAll(st) : Downloads.Resume(st, id); isError = no != null; return Done(no, "Resumed."); }
                case "retry_download": { string no = Downloads.Retry(st, id); isError = no != null; return Done(no, "Trying again."); }
                case "cancel_download": { string no = Downloads.Cancel(id); isError = no != null; return Done(no, "Cancelled."); }
            }
            isError = true;
            return "Unknown tool: " + name;
        }
    }

    // What Claude may save and where. It can be talked into things by a web page it reads, so: only the download folders, and
    // nothing Windows would run.
    static class ClaudeGuard
    {
        public const string NoProgramsText = "Refill doesn't let Claude download programs or scripts. Add it in Refill yourself if you want it.";

        static readonly HashSet<string> Programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "exe", "msi", "msp", "msix", "msixbundle", "appx", "appxbundle", "appinstaller", "application", "appref-ms", "bat", "cmd", "com",
            "scr", "pif", "cpl", "dll", "ocx", "xll", "wll", "msu", "diagcab", "xbap", "website", "rdp", "sys", "drv", "vb", "vbs", "vbe", "js", "jse", "ws", "wsf", "wsh", "wsc", "sct", "ps1", "psm1",
            "psd1", "ps1xml", "hta", "lnk", "url", "reg", "inf", "scf", "msc", "jar", "jnlp", "gadget", "chm", "hlp", "library-ms",
            "search-ms", "settingcontent-ms", "py", "pyw", "ahk", "blocked",
        };

        // not programs, but a double-click mounts them, runs what is in them or reaches out to a server: never opened straight
        // out of an archive (Claude may still download a disk image)
        static readonly HashSet<string> Doors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "iso", "img", "vhd", "vhdx", "theme", "themepack", "deskthemepack", "docm", "dotm", "xlsm", "xlam", "pptm", "ppam", "ppsm",
        };
        public static bool Runs(string name)
        {
            string n = (name ?? "").TrimEnd('.', ' ');
            int dot = n.LastIndexOf('.');
            return dot >= 0 && Doors.Contains(n.Substring(dot + 1));
        }

        public static bool IsProgram(string name)
        {
            string n = (name ?? "").TrimEnd('.', ' ');   // Windows drops these from the end of a name
            int dot = n.LastIndexOf('.');
            return dot >= 0 && Programs.Contains(n.Substring(dot + 1));
        }

        // a web link whose file name says it's a program (a bare "https://example.com" is a site, not a .com file)
        public static bool IsProgramLink(string url) =>
            Downloads.IsWebLink(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && u.AbsolutePath.Trim('/').Length > 0 && IsProgram(Downloads.NameFromUrl(url));

        public static bool FolderAllowed(Settings st, string folder)
        {
            string Norm(string p)
            {
                try { return Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar; }
                catch { return ""; }
            }
            bool Inside(string path, string dir) => dir.Length > 0 && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase);

            string f = (folder ?? "").Trim();
            if (f.IndexOf(':', Math.Min(2, f.Length)) >= 0) return false;   // "folder:stream"
            f = Norm(f);
            if (f.Length == 0) return false;
            // never where Windows starts things from, or Refill's own data, even if a download folder contains them
            var never = new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Paths.DataDir };
            if (never.Where(n => !string.IsNullOrEmpty(n)).Any(n => Inside(f, Norm(n)))) return false;
            var roots = new List<string> { st.DownloadDir, Paths.Downloads, st.DlQuickFolder, st.FilesRoot };
            if (!string.IsNullOrWhiteSpace(st.FilesRoot)) roots.Add(st.GalleryDir);
            return roots.Where(r => !string.IsNullOrWhiteSpace(r) && Path.IsPathRooted(r)).Any(r => Inside(f, Norm(r)));
        }

        // a finished download that turned out to be a program (the server chose its name, or its bytes gave it the ending):
        // renamed so Windows won't run it, and shown as failed. Nothing is deleted.
        // files: what aria2 says a torrent saved, so only its own files are touched in a folder that was already there
        public static bool Block(DlItem it, IEnumerable<string> files = null)
        {
            if (!it.NoPrograms) return false;
            if (it.Torrent || it.Kind == "torrent")
                if (Directory.Exists(it.Path)) return BlockIn(it, files);
            if (!File.Exists(it.Path) || !IsProgram(it.Path)) return false;
            try
            {
                string dst = Mover.FreeName(Path.GetDirectoryName(it.Path), Path.GetFileName(it.Path) + ".blocked");
                File.Move(it.Path, dst);
                it.Path = dst; it.Name = Path.GetFileName(dst);
            }
            catch (Exception ex) { Log.Write("couldn't block " + it.Path + ": " + ex.Message); }
            it.State = "error";
            it.Error = "Claude asked for this and it is a program, so Refill blocked it. It's saved with .blocked on the end.";
            return true;
        }

        // a torrent of several files: its programs are renamed the same way, the rest stays as it is
        static bool BlockIn(DlItem it, IEnumerable<string> files)
        {
            int n = 0;
            foreach (var f in (files ?? new string[0]).Where(x => !string.IsNullOrEmpty(x)).Select(x => x.Replace('/', '\\')).ToList())
                try
                {
                    if (!IsProgram(f) || !Paths.Under(f, it.Path) || !File.Exists(f)) continue;
                    n++;
                    File.Move(f, Mover.FreeName(Path.GetDirectoryName(f), Path.GetFileName(f) + ".blocked"));
                }
                catch (Exception ex) { Log.Write("couldn't block " + f + ": " + ex.Message); }
            if (n == 0) return false;
            it.State = "error";
            it.Error = "Claude asked for this and it has " + (n == 1 ? "a program" : n + " programs") + " in it, so Refill blocked " + (n == 1 ? "it" : "them") + ": saved with .blocked on the end.";
            return true;
        }

        // where Claude may send Refill: the web, not this PC or the home network (a page it reads could name a router's address)
        public static string LinkRefused(Settings st, string url)
        {
            url = (url ?? "").Trim().Trim('"');
            if (Downloads.IsWebLink(url))
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;   // Add says what is wrong with it
                return Public(u) ? null : HomeText;
            }
            if (Downloads.IsMagnet(url) || url.Length == 0 || !Path.IsPathRooted(url)) return null;
            string dir; try { dir = Path.GetDirectoryName(Path.GetFullPath(url)); } catch { return null; }
            return FolderAllowed(st, dir) ? null : "Refill only lets Claude open torrent files in the download folder or the Refill folders.";
        }
        public const string HomeText = "Refill doesn't let Claude download from this PC or the home network. Add the link in Refill yourself if you want it.";
        internal static Func<Uri, bool> PublicForTest;
        static bool Public(Uri u) => PublicForTest != null ? PublicForTest(u) : LookEdit.Outside(u.Scheme == "http" || u.Scheme == "https" ? u : new UriBuilder(u) { Scheme = "http", Port = -1 }.Uri);

        // a request that follows redirects itself, so none of them leads into the home network. null: refused
        public static System.Net.HttpWebResponse Ask(Uri at, string method, out System.Net.HttpWebRequest req, Action<System.Net.HttpWebRequest> set = null)
        {
            req = null;
            if (at.Scheme != "http" && at.Scheme != "https") return null;
            for (int hop = 0; hop < 8; hop++)
            {
                if (!Public(at)) return null;
                req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(at);
                req.Method = method; req.Timeout = 8000; req.UserAgent = Aria2.DefaultAgent; req.AllowAutoRedirect = false; set?.Invoke(req);
                var res = (System.Net.HttpWebResponse)req.GetResponse();
                string next = (int)res.StatusCode >= 300 && (int)res.StatusCode < 400 ? res.Headers["Location"] : null;
                if (next == null) return res;
                req.Abort(); res.Dispose();
                at = new Uri(at, next);
                if (at.Scheme != "http" && at.Scheme != "https") return null;
            }
            return null;
        }

        // the pictures of a page Claude named: none from this PC or the home network, nor one that leads there. One per folder
        // of a site is asked where it leads (seen), so a long gallery doesn't take minutes
        public static bool PictureAllowed(string url, Dictionary<string, bool> seen)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "http" && u.Scheme != "https") return false;
            string folder = u.GetLeftPart(UriPartial.Path); folder = folder.Substring(0, folder.LastIndexOf('/') + 1);
            if (seen.TryGetValue(folder, out bool ok)) return ok;
            try { using (var res = Ask(u, "HEAD", out var req)) { ok = res != null; req?.Abort(); } }
            catch (Exception hid) { Log.Hidden(hid); ok = Public(u); }   // it refuses HEAD or doesn't answer: the download says so
            return seen[folder] = ok;
        }
    }

    // Settings > Get the extension: writes the Chrome / Edge / Brave extension (built into Refill.exe) to a folder, already paired
    static class BrowserExtension
    {
        public static string Folder => Path.Combine(Paths.DataDir, "extension");

        // the port moved (dlport= in settings.ini): the saved extension's config.json follows, its pairing code untouched
        public static bool FollowPort(int port)
        {
            try
            {
                string f = Path.Combine(Folder, "config.json");
                if (!File.Exists(f)) return false;
                var c = MiniJson.Parse(File.ReadAllText(f)) as Dictionary<string, object>;
                if (c == null) return false;
                string token = MiniJson.Str(c, "token") ?? "";
                if (c.TryGetValue("port", out var old) && Convert.ToInt32(old, System.Globalization.CultureInfo.InvariantCulture) == port) return false;
                var cfg = new Dictionary<string, object> { ["port"] = port, ["token"] = token };
                PourLink.Into(cfg, c);   // Pour's pairing rides along, never dropped
                File.WriteAllText(f, JsonOut.Write(cfg));
                return true;
            }
            catch (Exception ex) { Log.Write("extension port: " + ex.Message); return false; }
        }

        public static string Export(Settings st, out string dir)
        {
            dir = Folder;
            try
            {
                Directory.CreateDirectory(dir);
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                int n = 0;
                foreach (var res in asm.GetManifestResourceNames().Where(r => r.StartsWith("ext/")))
                {
                    string rel = res.Substring(4).Replace('\\', '/');
                    if (rel.Contains("..")) continue;
                    string to = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using (var s = asm.GetManifestResourceStream(res))
                    using (var f = File.Create(to)) s.CopyTo(f);
                    n++;
                }
                if (n == 0) return "This copy of Refill was built without the extension.";
                // the pairing: the extension reads this on start (only it can; the file isn't shared with web pages)
                // Pour's pairing too (the same extension sends streams to Pour), kept from the old file when Pour can't be read
                string cf = Path.Combine(dir, "config.json");
                Dictionary<string, object> old = null;
                try { if (File.Exists(cf)) old = MiniJson.Parse(File.ReadAllText(cf)) as Dictionary<string, object>; } catch (Exception hid) { Log.Hidden(hid); }
                var cfg = new Dictionary<string, object> { ["port"] = st.DlPort, ["token"] = st.DlToken };
                PourLink.Into(cfg, old);
                File.WriteAllText(cf, JsonOut.Write(cfg));
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
