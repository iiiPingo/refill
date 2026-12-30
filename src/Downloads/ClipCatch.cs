using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Refill
{
    enum ClipKind { None, File, Video }

    // Settings > Downloads > "Catch copied links" (off by default). The watcher listens for clipboard changes (no polling);
    // a copied download link gets a small popup: file links download with Refill, video pages go to Pour.
    static class ClipCatch
    {
        // sites whose pages are videos: those go to Pour (yt-dlp), never to aria2
        static readonly string[] VideoHosts =
        {
            "youtube.com", "youtu.be", "vimeo.com", "twitch.tv", "tiktok.com", "instagram.com", "x.com", "twitter.com",
            "dailymotion.com", "soundcloud.com", "reddit.com", "v.redd.it", "facebook.com", "fb.watch", "bilibili.com",
            "streamable.com", "kick.com", "rumble.com", "bandcamp.com", "music.youtube.com", "nicovideo.jp", "osu.ppy.sh",
        };

        public static bool IsVideoHost(string host)
        {
            host = (host ?? "").ToLowerInvariant().TrimEnd('.');
            if (host.StartsWith("www.")) host = host.Substring(4);
            if (host.StartsWith("m.")) host = host.Substring(2);
            return VideoHosts.Any(h => host == h || host.EndsWith("." + h));
        }

        // what was copied: one link on its own (a link inside a paragraph is someone's text, not a download)
        public static (string link, ClipKind kind) Classify(string text)
        {
            string t = (text ?? "").Trim().Trim('"');
            if (t.Length == 0 || t.Length > 4000 || t.Any(char.IsWhiteSpace)) return ("", ClipKind.None);
            if (Downloads.IsMagnet(t)) return (t, ClipKind.File);
            if (!Downloads.IsWebLink(t) || !Uri.TryCreate(t, UriKind.Absolute, out var u)) return ("", ClipKind.None);
            if (IsVideoHost(u.Host)) return (t, ClipKind.Video);
            if (Downloads.LooksLikePage(t)) return ("", ClipKind.None);   // an ordinary page: nothing to download
            return (t, ClipKind.File);
        }

        // a change Refill made itself (Copy link, Copy path) is not a new link to offer
        public static bool IsOwnEcho(string ownerExe, string ourExe)
        {
            if (string.IsNullOrEmpty(ownerExe) || string.IsNullOrEmpty(ourExe)) return false;
            try { return string.Equals(Path.GetFullPath(ownerExe), Path.GetFullPath(ourExe), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // the exe that owns the clipboard right now, or "" (no owner, or we can't see it)
        public static string OwnerExe()
        {
            try
            {
                var w = Native.GetClipboardOwner();
                if (w == IntPtr.Zero) return "";
                Native.GetWindowThreadProcessId(w, out uint pid);
                if (pid == 0) return "";
                using (var p = Process.GetProcessById((int)pid)) return p.MainModule?.FileName ?? "";
            }
            catch { return ""; }
        }

        // the same link copied again (Ctrl+C twice, or copied from the popup's own page) is offered once per 10 minutes
        public sealed class Seen
        {
            readonly Dictionary<string, DateTime> at = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            public bool Fresh(string link, DateTime now)
            {
                foreach (var k in at.Where(x => now - x.Value > TimeSpan.FromMinutes(10)).Select(x => x.Key).ToList()) at.Remove(k);
                if (at.ContainsKey(link)) return false;
                at[link] = now;
                return true;
            }
        }

        public static DlRequest Request(string link) => new DlRequest { Url = link, Source = "Copied link" };

        // the popup for a copied link, or null when there is nothing to offer.
        // pourHandles: Pour is running with its own Watch clipboard on (it already offers the link, so Refill stays quiet)
        public static PopupItem Offer(ClipKind kind, string link, bool pourHandles, bool pourFound, Action<DlRequest> download, Func<string, bool> pour, bool refillVideos = false, string quality = "best")
        {
            if (kind == ClipKind.Video && refillVideos)
            {
                // Settings > Video links: Download in Refill (the default). The video engine looks at the page itself, so no question is asked here.
                string vhost = Uri.TryCreate(link, UriKind.Absolute, out var vu) ? vu.Host.Replace("www.", "") : "";
                var rv = new PopupItem { Kind = "link", Title = "Video link copied", Sub = vhost.Length > 0 ? vhost : "Refill can download it." };
                Func<string, Func<string>> take = id => () => { var q = Request(link); q.Mode = "video"; q.Quality = id; download(q); return null; };
                // his own pick from Settings (Video quality) is the bright button; the other one is what it isn't: sound, or the video
                string mine = VideoQ.Norm(quality);
                rv.Buttons.Add((mine == "mp3" ? VideoQ.Label("mp3") : VideoQ.Height(mine) > 0 ? "Download " + VideoQ.Label(mine) : "Download video", true, take(mine)));
                rv.Buttons.Add(mine == "mp3" ? ("Download video", false, take("best")) : (VideoQ.Label("mp3"), false, take("mp3")));
                return rv;
            }
            if (kind == ClipKind.Video)
            {
                if (pourHandles || !pourFound) return null;
                string host = Uri.TryCreate(link, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "";
                var v = new PopupItem { Kind = "link", Title = "Video link copied", Sub = (host.Length > 0 ? host + ". " : "") + "Pour can download it." };
                v.Buttons.Add(("Open in Pour", true, () => pour(link) ? null : "Couldn't start Pour"));
                return v;
            }
            if (kind != ClipKind.File) return null;
            var r = Request(link);
            string name = QuickDl.StartName(r);
            var item = new PopupItem { Kind = "link", Title = "Download with Refill?", Sub = name };
            item.Buttons.Add(("Download", true, () => { download(r); return null; }));
            var targets = ConvertHook.For(name);
            if (targets.Count > 0)   // the converter's entry point; it can swap this for a picker of all its targets
                item.Buttons.Add(("Download as " + ConvertHook.LabelOf(targets[0], name), false, () => { var c = Request(link); c.ConvertTo = targets[0]; download(c); return null; }));
            return item;
        }
    }

    // Pour, the video app: video pages go there. Found by its version resource, never by file name.
    static partial class PourLink
    {
        public const string MutexName = "Pour.SingleInstance.v1";

        public static bool Running()
        {
            try { using (System.Threading.Mutex.OpenExisting(MutexName)) return true; } catch { return false; }
        }

        // Pour's own "Watch clipboard" (on unless he turned it off): then Pour already offers the link and Refill stays quiet
        public static bool WatchesClipboard(string ini = null)
        {
            try
            {
                ini = ini ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "settings.ini");
                if (!File.Exists(ini)) return true;
                foreach (var l in File.ReadAllLines(ini))
                    if (l.StartsWith("clipboard=", StringComparison.OrdinalIgnoreCase)) return l.Substring(10).Trim() == "1";
                return true;
            }
            catch { return true; }
        }

        // where Pour is installed: beside Refill's own folder (Minibar), or %LOCALAPPDATA%\Programs\Pour
        public static string Find(string refillExe = null)
        {
            var spots = new List<string>();
            try
            {
                string me = refillExe ?? System.Windows.Forms.Application.ExecutablePath;
                string parent = Path.GetDirectoryName(Path.GetDirectoryName(me));
                if (!string.IsNullOrEmpty(parent)) spots.Add(Path.Combine(parent, "Pour"));
            }
            catch (Exception hid) { Log.Hidden(hid); }
            spots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Pour"));
            foreach (var dir in spots)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var exe in Directory.GetFiles(dir, "*.exe"))
                        if (IsPour(exe)) return exe;
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return null;
        }

        static bool IsPour(string exe)
        {
            try { return string.Equals(FileVersionInfo.GetVersionInfo(exe).ProductName, "Pour", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // Hand a video link to Pour. Pour 1.14 with its browser extension door on takes it as a job (Grab). Otherwise "Pour.exe --url <link>":
        // Pour ignores --url and just opens its panel, where the copied link is still on the clipboard.
        public static bool Send(string link, string pourExe = null)
        {
            string exe = pourExe ?? Find();
            if (exe == null) return false;
            if (Grab(link)) return true;   // Pour 1.14: the door takes it straight into Pour's list
            try { Process.Start(new ProcessStartInfo(exe, "--url \"" + link.Replace("\"", "%22") + "\"") { UseShellExecute = false })?.Dispose(); return true; }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }
    }

    // "Download and convert to..." : the converter (branch refill-converter) fills these in. Until then Formats is empty and
    // nothing offers converting. The contract:
    //   Formats(fileName)  the targets offered for a file of that name, e.g. { "MP4", "PDF" }; empty = no Convert button
    //   Run(item)          called once a download with ConvertTo set has finished (on a worker thread); converts item.Path
    static class ConvertHook
    {
        static int running;
        public static DateTime LastEnded;
        public static bool Running => System.Threading.Volatile.Read(ref running) > 0;
        // converts off the caller's thread, counted from now so "shut down when done" waits for it
        public static void Queue(DlItem item)
        {
            System.Threading.Interlocked.Increment(ref running);
            System.Threading.Tasks.Task.Run(() =>
            {
                try { Finished(item); }
                finally { LastEnded = DateTime.UtcNow; System.Threading.Interlocked.Decrement(ref running); }
            });
        }

        public static Func<string, IReadOnlyList<string>> Formats = _ => Array.Empty<string>();
        public static Action<DlItem> Run = _ => { };
        public static Func<string, string, string> Label = (target, name) => target;   // the button text for a target, e.g. "Searchable PDF (OCR)"

        public static string LabelOf(string target, string name) { try { return Label(target, name ?? "") ?? target; } catch { return target; } }

        public static IReadOnlyList<string> For(string name) { try { return Formats(name ?? "") ?? Array.Empty<string>(); } catch (Exception ex) { Log.Crash(ex); return Array.Empty<string>(); } }
        public static void Finished(DlItem it)
        {
            if (it == null || string.IsNullOrEmpty(it.ConvertTo)) return;
            try { Run(it); } catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
