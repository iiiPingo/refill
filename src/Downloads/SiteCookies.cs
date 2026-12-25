using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;

namespace Refill
{
    // A site's sign-in cookies only ever go to that site. aria2 (and .NET) send a Cookie header set by hand on to wherever
    // the server redirects, so Refill follows redirects itself and leaves the cookies behind when one leads elsewhere.
    static class SiteCookies
    {
        // may url be sent the cookies that came for home? Same site, and never from https down to plain http
        public static bool Allowed(string home, string url)
        {
            if (!Uri.TryCreate(home ?? "", UriKind.Absolute, out var h) || !Uri.TryCreate(url ?? "", UriKind.Absolute, out var u)) return false;
            if (!IsHttp(u) || (h.Scheme == "https" && u.Scheme != "https")) return false;
            return Downloads.SameSite(home, url);
        }

        static bool IsHttp(Uri u) => u.Scheme == "http" || u.Scheme == "https";

        // one request, redirects not followed. next = where it sends us, or null
        static HttpWebResponse Once(string at, string home, string cookie, Action<HttpWebRequest> set, out string next, out HttpWebRequest req)
        {
            req = (HttpWebRequest)WebRequest.Create(at);
            set(req);
            req.AllowAutoRedirect = false;
            if (!string.IsNullOrEmpty(cookie) && Allowed(home, at)) req.Headers[HttpRequestHeader.Cookie] = Downloads.OneLine(cookie);
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)req.GetResponse(); }
            catch (WebException we) when (we.Response is HttpWebResponse r && (int)r.StatusCode >= 300 && (int)r.StatusCode < 400) { resp = r; }
            next = null;
            int code = (int)resp.StatusCode;
            string to = code >= 300 && code < 400 ? resp.Headers["Location"] : null;
            if (!string.IsNullOrEmpty(to) && Uri.TryCreate(new Uri(at), to, out var n) && IsHttp(n))
                next = to.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? to : n.AbsoluteUri;   // a signed link stays as the server wrote it
            return resp;
        }

        // GetResponse with redirects followed by hand: the cookies go along only while the address is still their site
        public static HttpWebResponse Open(string url, string cookie, Action<HttpWebRequest> set)
        {
            string at = url;
            for (int hop = 0; ; hop++)
            {
                var resp = Once(at, url, cookie, set, out string next, out _);
                if (next == null) return resp;
                resp.Dispose();
                if (hop >= 10) throw new WebException("too many redirects");
                at = next;
            }
        }

        // what aria2 may be given. It sends the header along every redirect, so Refill looks first: a link that stays on
        // its site keeps its cookies; one that leads elsewhere is handed over as that other address, without them.
        // stayed (optional): folders already seen to stay, so a gallery's pictures aren't each asked about.
        public static (string url, string cookie) ForAria(string url, string cookie, string referer, string agent, HashSet<string> stayed = null)
        {
            if (string.IsNullOrEmpty(cookie) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || !IsHttp(u)) return (url, "");
            string folder = u.GetLeftPart(UriPartial.Path);
            folder = folder.Substring(0, folder.LastIndexOf('/') + 1);
            if (stayed != null && stayed.Contains(folder)) return (url, cookie);
            string at = url;
            var clock = Stopwatch.StartNew();
            try
            {
                for (int hop = 0; hop < 10 && clock.ElapsedMilliseconds < 8000; hop++)
                {
                    var resp = Once(at, url, cookie, req =>
                    {
                        req.Timeout = req.ReadWriteTimeout = 5000;
                        req.UserAgent = string.IsNullOrEmpty(agent) ? Aria2.DefaultAgent : agent;
                        if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
                        if (QuickDl.MaybeOnce(at)) req.Method = "HEAD"; else   // a one-time link: only the download itself may ask for the file
                        req.AddRange(0, 0);   // one byte: only where it leads matters
                    }, out string next, out var sent);
                    sent.Abort();   // a server that ignores the range would send the whole file
                    resp.Dispose();
                    if (next == null) { stayed?.Add(folder); return (url, cookie); }
                    if (!Allowed(url, next)) return (next, "");
                    at = next;
                }
                return (url, "");   // round in circles: no cookies
            }
            // the site refused or didn't answer: aria2 gets the link as it is, and says why if it can't either
            catch (Exception ex) { Log.Write("redirect check for " + u.Host + ": " + ex.GetType().Name); return (url, cookie); }
        }
    }
}
