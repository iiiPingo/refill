using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Finds the pictures on a gallery page: a Reddit post or gallery, or any web page with full-size image links or <img> tags.
    // No site logins and no scraping tricks; pages that need a sign-in or build their pictures with scripts are best sent from the
    // browser extension, which hands over the picture links it already sees.
    static class GalleryGrab
    {
        static readonly HashSet<string> ImgExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".jfif", ".tif", ".tiff", ".heic" };
        static readonly Regex Junk = new Regex(@"(sprite|favicon|logo|icon|avatar|emoji|badge|pixel|spacer|blank|tracking|1x1|placeholder|loading|spinner|button|banner-ad|/ads?/)", RegexOptions.IgnoreCase);

        public static (string title, List<string> images, string error) Find(string url, bool guarded = false)   // guarded: Claude named the page, so nothing on the way may lead into the home network
        {
            try
            {
                if (IsReddit(url))
                {
                    string json = Get(RedditJsonUrl(url), "application/json", guarded);
                    var (t, imgs) = ParseReddit(json);
                    return imgs.Count > 0 ? (t, imgs, null) : (t, imgs, "That Reddit post has no pictures.");
                }
                string html = Get(url, "text/html,application/xhtml+xml", guarded);
                var (title, images) = ParseHtml(html, url);
                return (title, images, images.Count == 0 ? "No pictures found on that page. If it needs a sign-in, send it from the browser extension." : null);
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r)
            {
                int code = (int)r.StatusCode;
                return ("", new List<string>(), code == 401 || code == 403 ? "The site wouldn't show that page (it may want you signed in). Try the browser extension." : "The page answered " + code + ".");
            }
            catch (Exception ex) { return ("", new List<string>(), "Couldn't open the page: " + ex.Message); }
        }

        public static int PageLimitMs = 45000;   // the whole page, start to end

        static string Get(string url, string accept, bool guarded)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception hid) { Log.Hidden(hid); }
            void Set(HttpWebRequest r)
            {
                r.UserAgent = Aria2.DefaultAgent;
                r.Accept = accept;
                r.Timeout = 20000;          // connecting and the first answer
                r.ReadWriteTimeout = 20000; // each read after that (the default is 5 minutes per read)
                r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            }
            HttpWebResponse Open()
            {
                if (guarded) return ClaudeGuard.Ask(new Uri(url), "GET", out _, Set) ?? throw new WebException(ClaudeGuard.HomeText);
                var req = (HttpWebRequest)WebRequest.Create(url); Set(req); return (HttpWebResponse)req.GetResponse();
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using (var resp = Open())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[65536];
                int n; long total = 0;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n); total += n;
                    if (total > 8 * 1024 * 1024) break;
                    if (clock.ElapsedMilliseconds > PageLimitMs) throw new WebException("The page took too long to load.", WebExceptionStatus.Timeout);   // a page that trickles forever
                }
                var enc = Encoding.UTF8;
                try { if (!string.IsNullOrEmpty(resp.CharacterSet)) enc = Encoding.GetEncoding(resp.CharacterSet); } catch (Exception hid) { Log.Hidden(hid); }
                return enc.GetString(ms.ToArray());
            }
        }

        // ------------------------------------------------------------ Reddit
        public static bool IsReddit(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Host.EndsWith("reddit.com", StringComparison.OrdinalIgnoreCase) || u.Host.Equals("redd.it", StringComparison.OrdinalIgnoreCase)) && u.AbsolutePath.Contains("/comments/");

        public static string RedditJsonUrl(string url)
        {
            var u = new Uri(url);
            return "https://www.reddit.com" + u.AbsolutePath.TrimEnd('/') + ".json?raw_json=1";
        }

        public static (string title, List<string> images) ParseReddit(string json)
        {
            var list = new List<string>();
            string title = "";
            var root = MiniJson.Parse(json);
            Dictionary<string, object> post = null;
            if (root is List<object> arr && arr.Count > 0)
                post = MiniJson.Obj(MiniJson.Arr(MiniJson.Obj(arr[0] as Dictionary<string, object>, "data"), "children")?.OfType<Dictionary<string, object>>().FirstOrDefault(), "data");
            if (post == null) return (title, list);
            title = MiniJson.Str(post, "title") ?? "";
            // a cross-post keeps its pictures on the original
            var cross = MiniJson.Arr(post, "crosspost_parent_list")?.OfType<Dictionary<string, object>>().FirstOrDefault();
            if (cross != null && MiniJson.Obj(cross, "media_metadata") != null) post = cross;

            var meta = MiniJson.Obj(post, "media_metadata");
            var order = MiniJson.Arr(MiniJson.Obj(post, "gallery_data"), "items")?.OfType<Dictionary<string, object>>().Select(i => MiniJson.Str(i, "media_id")).Where(x => x != null).ToList();
            if (meta != null)
            {
                foreach (var id in order ?? meta.Keys.ToList())
                {
                    var m = MiniJson.Obj(meta, id);
                    var s = MiniJson.Obj(m, "s");
                    string u = MiniJson.Str(s, "u") ?? MiniJson.Str(s, "gif");
                    if (!string.IsNullOrEmpty(u)) list.Add(WebUtility.HtmlDecode(u));
                }
            }
            if (list.Count == 0)
            {
                string direct = MiniJson.Str(post, "url_overridden_by_dest") ?? MiniJson.Str(post, "url") ?? "";
                if (IsImageUrl(direct)) list.Add(WebUtility.HtmlDecode(direct));
                else
                {
                    var src = MiniJson.Obj(MiniJson.Arr(MiniJson.Obj(post, "preview"), "images")?.OfType<Dictionary<string, object>>().FirstOrDefault(), "source");
                    string pu = MiniJson.Str(src, "url");
                    if (!string.IsNullOrEmpty(pu)) list.Add(WebUtility.HtmlDecode(pu));
                }
            }
            return (title, list.Distinct().ToList());
        }

        // ------------------------------------------------------------ any page
        public static bool IsImageUrl(string u)
        {
            if (!Uri.TryCreate(u ?? "", UriKind.Absolute, out var x) || (x.Scheme != "http" && x.Scheme != "https")) return false;
            return ImgExt.Contains(Path.GetExtension(x.AbsolutePath)) || Regex.IsMatch(x.Query, @"[?&](format|fm|ext)=(jpe?g|png|webp|gif|avif)", RegexOptions.IgnoreCase);
        }

        static string Abs(string baseUrl, string href)
        {
            href = WebUtility.HtmlDecode((href ?? "").Trim());
            if (href.Length == 0 || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) return null;
            try { return new Uri(new Uri(baseUrl), href).AbsoluteUri; } catch { return null; }
        }

        static string Attr(string tag, string name)
        {
            var m = Regex.Match(tag, @"\s" + Regex.Escape(name) + @"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
            return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value) : null;
        }

        // the widest picture in a srcset
        static string Biggest(string srcset)
        {
            if (string.IsNullOrWhiteSpace(srcset)) return null;
            string best = null; double bw = -1;
            foreach (var part in srcset.Split(','))
            {
                var bits = part.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (bits.Length == 0) continue;
                double w = 1;
                if (bits.Length > 1) double.TryParse(bits[1].TrimEnd('w', 'x', 'W', 'X'), NumberStyles.Float, CultureInfo.InvariantCulture, out w);
                if (w > bw) { bw = w; best = bits[0]; }
            }
            return best;
        }

        public static (string title, List<string> images) ParseHtml(string html, string pageUrl)
        {
            html = html ?? "";
            string title = "";
            var og = Regex.Match(html, @"<meta[^>]+property\s*=\s*[""']og:title[""'][^>]*>", RegexOptions.IgnoreCase);
            if (og.Success) title = Attr(og.Value, "content") ?? "";
            if (title.Length == 0) { var t = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline); if (t.Success) title = t.Groups[1].Value; }
            title = WebUtility.HtmlDecode(Regex.Replace(title, @"\s+", " ")).Trim();

            // 1) links that point straight at full-size pictures (classic galleries: a thumbnail inside a link to the big one)
            var linked = new List<string>();
            foreach (Match m in Regex.Matches(html, @"<a\s[^>]*>", RegexOptions.IgnoreCase))
            {
                string u = Abs(pageUrl, Attr(m.Value, "href"));
                if (u != null && IsImageUrl(u) && !Junk.IsMatch(u)) linked.Add(u);
            }
            // 2) the pictures shown on the page
            var shown = new List<string>();
            foreach (Match m in Regex.Matches(html, @"<(img|source)\s[^>]*>", RegexOptions.IgnoreCase))
            {
                string tag = m.Value;
                string u = Abs(pageUrl, Biggest(Attr(tag, "data-srcset")) ?? Biggest(Attr(tag, "srcset")) ?? Attr(tag, "data-src") ?? Attr(tag, "data-original") ?? Attr(tag, "data-lazy-src") ?? Attr(tag, "data-full") ?? Attr(tag, "src"));
                if (u == null || Junk.IsMatch(u) || u.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue;
                // skip pictures the page itself says are tiny
                if (int.TryParse(Attr(tag, "width") ?? "", out int w) && w > 0 && w < 100) continue;
                if (int.TryParse(Attr(tag, "height") ?? "", out int h) && h > 0 && h < 100) continue;
                if (!IsImageUrl(u) && !Regex.IsMatch(u, @"/(images?|img|photos?|media|uploads?)/", RegexOptions.IgnoreCase)) continue;
                shown.Add(u);
            }
            var pick = (linked.Distinct().Count() >= 2 ? linked : shown).Distinct().ToList();
            if (pick.Count == 0)
            {
                var ogi = Regex.Match(html, @"<meta[^>]+property\s*=\s*[""']og:image[""'][^>]*>", RegexOptions.IgnoreCase);
                string u = ogi.Success ? Abs(pageUrl, Attr(ogi.Value, "content")) : null;
                if (u != null) pick.Add(u);
            }
            return (title, pick.Take(2000).ToList());
        }

        // "007 sunset.jpg": numbered so the pictures keep the page's order in the Gallery
        public static string FileNameFor(string url, int index, int count)
        {
            string name = Downloads.NameFromUrl(url);
            string ext = Path.GetExtension(name);
            if (!ImgExt.Contains(ext))
            {
                var m = Regex.Match(url, @"[?&](?:format|fm|ext)=(jpe?g|png|webp|gif|avif)", RegexOptions.IgnoreCase);
                ext = m.Success ? "." + m.Groups[1].Value.ToLowerInvariant() : ".jpg";
                name = Path.GetFileNameWithoutExtension(name);
                if (name.Length == 0 || name.Length > 60) name = "image";
                name += ext;
            }
            int digits = Math.Max(2, count.ToString(CultureInfo.InvariantCulture).Length);
            return (index + 1).ToString("D" + digits, CultureInfo.InvariantCulture) + " " + name;
        }
    }
}
