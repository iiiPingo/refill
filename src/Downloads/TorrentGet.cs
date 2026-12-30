using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace Refill
{
    // .torrent files: reads the name inside one, and fetches one from a web link (nyaa and other trackers) so the debrid
    // service gets the file itself instead of a link it would take for a magnet.
    static class TorrentGet
    {
        public const int MaxBytes = 10 * 1024 * 1024;
        public static string Folder => Path.Combine(Paths.DataDir, "torrents");

        // the copies kept here are for Retry: one no row in the list needs any more goes after a day
        public static void Sweep(List<DlItem> rows, DateTime nowUtc)
        {
            try
            {
                if (rows == null || !Directory.Exists(Folder)) return;
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var x in rows) { used.Add(Path.GetFileName(x.Url.Replace('\\', '/'))); used.Add(x.Id + ".torrent"); }
                foreach (var f in Directory.GetFiles(Folder, "*.torrent"))
                    if (!used.Contains(Path.GetFileName(f)) && nowUtc - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(1)) File.Delete(f);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        // tests: answers a link with bytes (or throws) instead of going online
        public static Func<string, byte[]> GetForTest;

        public static bool Looks(byte[] b) => b != null && b.Length > 10 && b[0] == (byte)'d';

        // the torrent's own name ("info" > "name.utf-8" or "name"), or "" when it has none or isn't a torrent
        public static string NameOf(byte[] data)
        {
            try
            {
                if (!Looks(data)) return "";
                int i = 0;
                if (!(Read(data, ref i, 0) is Dictionary<string, object> top)) return "";
                if (!(top.TryGetValue("info", out var v) && v is Dictionary<string, object> info)) return "";
                object n;
                if (!info.TryGetValue("name.utf-8", out n) && !info.TryGetValue("name", out n)) return "";
                return n is byte[] bytes ? Downloads.CleanName(Encoding.UTF8.GetString(bytes)) : "";
            }
            catch { return ""; }
        }

        // the torrent's total size from its metadata ("length", or every file's "length"), 0 when it can't be told
        public static long SizeOf(byte[] data)
        {
            try
            {
                if (!Looks(data)) return 0;
                int i = 0;
                if (!(Read(data, ref i, 0) is Dictionary<string, object> top)) return 0;
                if (!(top.TryGetValue("info", out var v) && v is Dictionary<string, object> info)) return 0;
                if (info.TryGetValue("length", out var one) && one is long l1) return Math.Max(0, l1);
                long sum = 0;
                if (info.TryGetValue("files", out var fl) && fl is List<object> files)
                    foreach (var f in files) if (f is Dictionary<string, object> fd && fd.TryGetValue("length", out var n) && n is long ln) sum += Math.Max(0, ln);
                return sum;
            }
            catch { return 0; }
        }

        // the names of the files inside a .torrent file (none when it can't be read)
        public static List<string> FilesIn(string path)
        {
            var names = new List<string>();
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length > MaxBytes) return names;
                int i = 0;
                if (!(Read(File.ReadAllBytes(path), ref i, 0) is Dictionary<string, object> top) || !(top.TryGetValue("info", out var v) && v is Dictionary<string, object> info)) return names;
                void Add(Dictionary<string, object> d, string key) { if (d.TryGetValue(key, out var o)) { if (o is List<object> l) o = l.Count > 0 ? l[l.Count - 1] : null; if (o is byte[] b) names.Add(Encoding.UTF8.GetString(b)); } }
                if (info.TryGetValue("files", out var fl) && fl is List<object> files) { foreach (var f in files) if (f is Dictionary<string, object> fd) { Add(fd, "path"); Add(fd, "path.utf-8"); } }
                else { Add(info, "name"); Add(info, "name.utf-8"); }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return names;
        }

        public static long SizeOfFile(string path)
        {
            try { var fi = new FileInfo(path); return fi.Exists && fi.Length <= MaxBytes ? SizeOf(File.ReadAllBytes(path)) : 0; } catch { return 0; }
        }

        // a magnet's "xl=" (exact length), when the link has one
        public static long SizeOfMagnet(string magnet)
        {
            try
            {
                int q = (magnet ?? "").IndexOf('?');
                if (q < 0) return 0;
                foreach (var part in magnet.Substring(q + 1).Split('&'))
                    if (part.StartsWith("xl=", StringComparison.OrdinalIgnoreCase) && long.TryParse(part.Substring(3), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long n) && n > 0) return n;
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return 0;
        }

        public static string NameOfFile(string path)
        {
            try { var fi = new FileInfo(path); return fi.Exists && fi.Length <= MaxBytes ? NameOf(File.ReadAllBytes(path)) : ""; } catch { return ""; }
        }

        // bencode: d...e dictionaries, l...e lists, i...e numbers, len:bytes strings. Keys come back as text, strings as bytes.
        static object Read(byte[] b, ref int i, int depth)
        {
            if (depth > 64 || i >= b.Length) throw new FormatException();
            byte c = b[i];
            if (c == 'd')
            {
                i++;
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                while (i < b.Length && b[i] != 'e')
                {
                    var k = Read(b, ref i, depth + 1) as byte[];
                    if (k == null) throw new FormatException();
                    d[Encoding.UTF8.GetString(k)] = Read(b, ref i, depth + 1);
                }
                i++;
                return d;
            }
            if (c == 'l')
            {
                i++;
                var l = new List<object>();
                while (i < b.Length && b[i] != 'e') l.Add(Read(b, ref i, depth + 1));
                i++;
                return l;
            }
            if (c == 'i')
            {
                int end = Array.IndexOf(b, (byte)'e', i);
                if (end < 0) throw new FormatException();
                long.TryParse(Encoding.ASCII.GetString(b, i + 1, end - i - 1), out long n);
                i = end + 1;
                return n;
            }
            if (c >= '0' && c <= '9')
            {
                int colon = Array.IndexOf(b, (byte)':', i);
                if (colon < 0 || colon - i > 10) throw new FormatException();
                int len = int.Parse(Encoding.ASCII.GetString(b, i, colon - i));
                if (len < 0 || colon + 1 + len > b.Length) throw new FormatException();
                var s = new byte[len];
                Buffer.BlockCopy(b, colon + 1, s, 0, len);
                i = colon + 1 + len;
                return s;
            }
            throw new FormatException();
        }

        // fetches a .torrent link with the browser's sign-in, keeps it in %APPDATA%\Refill\torrents. Returns the file, or null and why.
        public static string Fetch(string url, string id, string cookie, string referer, string agent, out string error)
        {
            error = null;
            byte[] data;
            try { data = GetForTest != null ? GetForTest(url) : Get(url, cookie, referer, agent); }
            catch (WebException ex) when (ex.Response is HttpWebResponse r)
            {
                int code = (int)r.StatusCode;
                error = code == 401 || code == 403 ? "The site wouldn't give the torrent file (it may want you signed in). Try the browser extension." : "The site answered " + code + " for the torrent file.";
                return null;
            }
            catch (Exception ex) { error = "Couldn't get the torrent file: " + ex.Message; return null; }
            if (!Looks(data) || NameOf(data).Length == 0) { error = "That link didn't give a torrent file (the site may want you signed in)."; return null; }
            try
            {
                Directory.CreateDirectory(Folder);
                string f = Path.Combine(Folder, (string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString("N") : id) + ".torrent");
                File.WriteAllBytes(f, data);
                return f;
            }
            catch (Exception ex) { error = "Couldn't save the torrent file: " + ex.Message; return null; }
        }

        static byte[] Get(string url, string cookie, string referer, string agent)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception hid) { Log.Hidden(hid); }
            using (var resp = SiteCookies.Open(url, cookie, req =>
            {
                req.UserAgent = string.IsNullOrEmpty(agent) ? Aria2.DefaultAgent : agent;
                req.Accept = "application/x-bittorrent, */*";
                req.Timeout = 15000; req.ReadWriteTimeout = 15000;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            }))
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[65536];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > MaxBytes) throw new InvalidDataException("the file is too big for a torrent");
                }
                return ms.ToArray();
            }
        }
    }
}
