using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Refill
{
    // Downloads that fail for a passing reason, links that run out, sites that refuse, and a PC that would fall asleep.
    static partial class Downloads
    {
        // waits before each new try, in seconds: a bit over 2 hours in all. Time without an internet connection doesn't count
        internal static readonly int[] RetryWaits = { 5, 15, 30, 60, 120, 300, 600, 1200, 1800, 3600 };
        public const string CantResume = "This site can't continue a half-finished download. Retry starts it over.";

        // a failure worth trying again by itself: the connection, the name lookup, or a busy server. Never 404, 403, a full disk or a sign-in.
        public static bool Passing(string code, string msg)
        {
            msg = msg ?? "";
            if (code == "29" || Dropped(code, msg)) return true;
            if (code == "22" || code == "1") return Regex.IsMatch(msg, @"status=(429|5\d\d)|\bEOF\b|No URI available", RegexOptions.IgnoreCase);
            return false;
        }

        // the connection itself: a time out, no way to the site, no name lookup
        // (aria2 files "a socket operation was attempted to an unreachable network" and "actively refused it" under 1, its catch-all)
        internal static bool Dropped(string code, string msg) => code == "2" || code == "6" || code == "19"
            || code == "1" && Regex.IsMatch(msg ?? "", @"\bEOF\b|No URI available|connect|resolve|network|unreachable|refused|reset|timed? ?out", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(msg ?? "", @"certificate|SSL|TLS", RegexOptions.IgnoreCase);

        // "pinterest.com" out of a download's link, for a sentence ("" for a torrent)
        static string SiteOf(DlItem it) => it != null && it.Kind != "torrent" && Uri.TryCreate(it.Url, UriKind.Absolute, out var u) && u.Host.Length > 0
            ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host.Substring(4) : u.Host) : "";
        internal static string Unreached(string site) => "Couldn't reach " + (site.Length > 0 ? site : "anyone who has it") + ".";
        internal const string ThenRetry = " Check your connection, then Retry.";

        // what the row says while it waits for its next try
        static string WhyWaiting(DlItem it, string code, string msg) => Dropped(code, msg) ? Unreached(SiteOf(it)) : CanFreshen(it) && !Passing(code, msg) ? "The link ran out." : (SiteOf(it).Length > 0 ? SiteOf(it) : "The site") + " is busy.";
        internal static string TryingIn(DateTime at, DateTime now)
        {
            double s = (at - now).TotalSeconds;
            return s <= 1 ? "Trying again now" : s < 90 ? "Trying again in " + (int)Math.Ceiling(s) + " s" : "Trying again in " + (int)Math.Round(s / 60) + " min";
        }

        // a video that couldn't reach its site: the same waits (yt-dlp has no codes, so the caller has read its words)
        internal static bool VideoLater(DlItem it)
        {
            if (it.Tries >= RetryWaits.Length) return false;
            it.State = "paused"; it.Speed = 0; it.Lease = ""; it.Error = Unreached(HostOf(it.Url));
            it.StartAt = DateTime.UtcNow.AddSeconds(RetryWaits[it.Tries++]);
            return true;
        }

        // the download has stopped with an error: true when it now waits to be tried again instead
        internal static bool TryLater(DlItem it, string code, string msg, bool offline = false)
        {
            if (it.Kind != "file" && it.Kind != "torrent") return false;
            if (offline && Dropped(code, msg))
            {
                // this PC has no internet: look again every half minute for as long as it takes, without using up a try
                it.TriedAt = it.Have; it.State = "paused"; it.Gid = ""; it.Speed = 0; it.Error = Unreached(SiteOf(it));
                it.StartAt = DateTime.UtcNow.AddSeconds(30);
                return true;
            }
            // a TorBox or Real-Debrid link stops working after a while: a refusal gets a new one
            bool stale = CanFreshen(it) && (code == "22" || code == "24" || code == "3");
            if (!stale && !Passing(code, msg)) return false;
            if (it.Have > it.TriedAt) it.Tries = 0;   // it got further than last time: the count starts again
            if (it.Tries >= (stale ? 2 : RetryWaits.Length)) return false;
            it.TriedAt = it.Have;
            it.State = "paused"; it.Gid = ""; it.Speed = 0;
            it.StartAt = DateTime.UtcNow.AddSeconds(RetryWaits[it.Tries++]);
            it.Error = WhyWaiting(it, code, msg);
            return true;
        }

        // "tb:torrent:file" (TorBox) or "rd:<the link Real-Debrid unlocked>": enough to ask for a new download link
        internal static bool CanFreshen(DlItem it) => it.Remote.StartsWith("tb:", StringComparison.Ordinal) || it.Remote.StartsWith("rd:", StringComparison.Ordinal);

        // a new link from the service for one of its files (null when there's no way to get one)
        internal static string FreshLink(Settings st, DlItem it)
        {
            if (it.Remote.StartsWith("rd:", StringComparison.Ordinal))
            {
                if (!st.HasDebrid || DebridClient.ProviderDisplayName(st.Debrid) != "Real-Debrid") return null;
                var u = client.UnrestrictAsync(st.Debrid, st.DebridKey, it.Remote.Substring(3), "", CancellationToken.None).GetAwaiter().GetResult();
                return u.IsOk ? u.Value.Url : null;
            }
            var p = it.Remote.Split(':');
            if (p.Length != 3 || p[0] != "tb" || !int.TryParse(p[2], out int file) || !st.HasDebrid || DebridClient.ProviderDisplayName(st.Debrid) != "TorBox") return null;
            var r = client.ResolveFileLinkAsync(st.Debrid, st.DebridKey, new DebridTorrent { Provider = "torbox", TorrentId = p[1] }, new DebridFile { Id = file }, CancellationToken.None).GetAwaiter().GetResult();
            return r.IsOk ? r.Value : null;
        }

        // before a retry: a half file that can never be carried on is removed, so the new try starts clean
        static void ClearDeadHalf(DlItem it)
        {
            try
            {
                if (it.Path.Length == 0) return;
                var control = new FileInfo(it.Path + ".aria2");
                if (!control.Exists) return;
                // empty: the disk filled up while it was written, and aria2 gives up on it for ever after
                // (the half file first: if it is locked, its .aria2 stays and it never looks finished)
                if (control.Length == 0 || it.Error == CantResume) { if (File.Exists(it.Path)) File.Delete(it.Path); control.Delete(); }
            }
            catch (Exception ex) { Log.Write("retry: " + ex.Message); }
        }

        // the browser is about to drop its own copy: ask the site first. A refusal, or a web page where a file was expected,
        // leaves the download with the browser. No answer in time counts as yes, as before.
        public static Func<DlRequest, bool> SiteRefuses = DefaultSiteRefuses;
        static bool DefaultSiteRefuses(DlRequest r)
        {
            if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return false;
            // a HEAD first: some links work only once, and a real request would use one up. Only a "no" is asked again properly
            return Asks(r, u, "HEAD") && Asks(r, u, "GET");
        }

        static bool Asks(DlRequest r, Uri u, string method)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(u);
                req.Method = method;
                req.AllowAutoRedirect = false;   // the cookie is for this address only
                req.Timeout = 5000;
                req.UserAgent = OneLine(r.Agent).Length > 0 ? OneLine(r.Agent) : Aria2.DefaultAgent;
                if (OneLine(r.Cookie).Length > 0) req.Headers[HttpRequestHeader.Cookie] = OneLine(r.Cookie);
                if (Uri.TryCreate(OneLine(r.Referer), UriKind.Absolute, out var from)) req.Referer = from.AbsoluteUri;
                try
                {
                    using (var res = (HttpWebResponse)req.GetResponse())
                    {
                        bool page = (res.ContentType ?? "").StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
                                    && (res.Headers["Content-Disposition"] ?? "").Length == 0 && !LooksLikePage(r.Url) && Path.GetExtension(r.Name ?? "").Length > 1
                                    && !(r.Name ?? "").EndsWith(".htm", StringComparison.OrdinalIgnoreCase) && !(r.Name ?? "").EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                        req.Abort();   // only the answer's headers were wanted
                        return page;
                    }
                }
                catch (WebException we) when (we.Response is HttpWebResponse hr)
                {
                    int code = (int)hr.StatusCode;
                    hr.Dispose();
                    return code == 401 || code == 403 || code == 404 || code == 410 || method == "HEAD" && code >= 400;
                }
            }
            catch { return false; }
        }
    }

    // keeps the PC awake while something is downloading (the screen may still turn off)
    static class Awake
    {
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        static bool held;
        // one waiting a few minutes for its next try counts too: asleep, the PC would never get to it
        public static bool Wanted(List<DlItem> list) => list.Any(x => x.State == "active" || x.State == "waiting" && x.Gid.Length > 0
            || x.State == "paused" && x.Tries > 0 && x.Gid.Length == 0 && x.StartAt != DateTime.MinValue && x.StartAt < DateTime.UtcNow.AddMinutes(35));
        // always called from the same thread: Windows ties the request to it
        public static void Hold(bool on)
        {
            if (on == held || Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            held = on;
            const uint Continuous = 0x80000000, SystemRequired = 0x1;
            SetThreadExecutionState(on ? Continuous | SystemRequired : Continuous);
        }
    }
}
