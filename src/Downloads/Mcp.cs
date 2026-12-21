using System;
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

        public static int Run()
        {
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
            Tool("download", "Download a file, magnet link or .torrent with Refill. With TorBox or Real-Debrid set up in Refill, magnets and file-host links go through that service; without one, a magnet downloads peer to peer on this PC. Returns the download's id.",
                new Dictionary<string, object>
                {
                    ["url"] = Prop("string", "The link: https://…, ftp://…, magnet:?… or a .torrent file path."),
                    ["name"] = Prop("string", "Optional file name to save as."),
                    ["folder"] = Prop("string", "Optional folder to save into. Default: the user's download folder (where Refill sorts from)."),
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

        static string Call(string name, Dictionary<string, object> a, out bool isError)
        {
            isError = false;
            var st = Settings.Load();
            string id = MiniJson.Str(a, "id") ?? "";
            string Done(string err, string ok) { if (err != null) return err; return ok; }
            switch (name)
            {
                case "download":
                case "download_images":
                {
                    string url = MiniJson.Str(a, "url") ?? "";
                    if (!Aria2.Installed) { isError = true; return "aria2 isn't installed yet. Ask the user to open Refill > Downloads and click Install aria2."; }
                    string folder = (MiniJson.Str(a, "folder") ?? "").Trim();
                    // a relative folder would land in two places (this process's folder and aria2's), so only full paths
                    if (folder.Length > 0 && !(Path.IsPathRooted(folder) && folder.Length > 2 && folder[1] == ':')) { isError = true; return "folder must be a full path on this PC, like C:\\Users\\you\\Downloads."; }
                    var req = new DlRequest { Url = url, Name = MiniJson.Str(a, "name") ?? "", Dir = folder, Source = "Claude", Mode = name == "download_images" ? "gallery" : "auto" };
                    // the watcher first, so aria2 belongs to it and keeps going when Claude closes
                    if (!string.IsNullOrWhiteSpace(st.FilesRoot) && !Watcher.Running())
                    {
                        Watcher.EnsureRunning();
                        for (int w = 0; w < 30 && !Watcher.Running(); w++) System.Threading.Thread.Sleep(100);
                    }
                    var res = Downloads.Add(st, req);
                    if (res.Error != null) { isError = true; return res.Error; }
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
                case "pause_download": return Done(id == "all" ? Downloads.PauseAll() : Downloads.Pause(id), "Paused.");
                case "resume_download": return Done(id == "all" ? Downloads.ResumeAll(st) : Downloads.Resume(st, id), "Resumed.");
                case "retry_download": return Done(Downloads.Retry(st, id), "Trying again.");
                case "cancel_download": return Done(Downloads.Cancel(id), "Cancelled.");
            }
            isError = true;
            return "Unknown tool: " + name;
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
