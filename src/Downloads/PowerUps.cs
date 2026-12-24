using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Tidy download names (power-up, each part off by default): %20 and "download (3)" cleaned up, the date or the site in front.
    // Programs keep their name, since installers often check it.
    static class NameTidy
    {
        static readonly string[] Programs = { ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".ps1", ".dll", ".sys", ".reg", ".vbs", ".scr", ".com" };

        public static bool Any(Settings st) => st != null && (st.DlCleanNames || st.DlCleanDate || st.DlCleanSite);

        public static string Tidy(Settings st, string name, string site, DateTime when)
        {
            if (!Any(st) || string.IsNullOrWhiteSpace(name)) return name ?? "";
            string ext = Path.GetExtension(name);
            if (Programs.Contains(ext.ToLowerInvariant())) return name;
            string stem = ext.Length > 0 ? name.Substring(0, name.Length - ext.Length) : name;
            if (st.DlCleanNames)
            {
                if (Regex.IsMatch(stem, "%[0-9A-Fa-f]{2}")) { try { stem = Uri.UnescapeDataString(stem); } catch (Exception hid) { Log.Hidden(hid); } }
                stem = Regex.Replace(stem, @"(\s*\(\d{1,3}\))+$", "");          // "report (3)"
                stem = Regex.Replace(stem, @"[_+]+", " ");                       // under_scores and plus+signs
                stem = Regex.Replace(stem, @"\s+", " ").Trim(' ', '-', '.');
                if (stem.Length == 0) stem = ext.Length > 0 ? name.Substring(0, name.Length - ext.Length) : name;
                ext = ext.ToLowerInvariant();
            }
            site = (site ?? "").Trim().ToLowerInvariant();
            if (site.StartsWith("www.")) site = site.Substring(4);
            // a name already tidied (a retry, a second hand-off) isn't given the date or the site twice
            string date = when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var had = Regex.Match(stem, @"^\d{4}-\d{2}-\d{2} ");
            if (had.Success) stem = stem.Substring(had.Length);
            if (st.DlCleanSite && site.Length > 0 && !stem.StartsWith(site + " ", StringComparison.OrdinalIgnoreCase)) stem = site + " - " + stem;
            if (had.Success) stem = had.Value + stem;
            else if (st.DlCleanDate) stem = date + " " + stem;
            return Downloads.CleanName(stem + ext);
        }

        // the site to put in front: the page it came from, else the link's own site
        public static string SiteOf(DlRequest r)
        {
            foreach (var u in new[] { r.Referer, r.Url })
                if (Uri.TryCreate((u ?? "").Trim(), UriKind.Absolute, out var x) && (x.Scheme == "http" || x.Scheme == "https")) return x.Host.StartsWith("www.") ? x.Host.Substring(4) : x.Host;
            return "";
        }
    }

    // "Check a checksum" (power-up): he pastes the hash a site shows, Refill works out which kind it is and compares
    static class Checksum
    {
        public static string Clean(string typed)
        {
            string t = (typed ?? "").Trim();
            int colon = t.LastIndexOf(':'); if (colon >= 0 && colon < 12) t = t.Substring(colon + 1);   // "sha256:abc…"
            t = Regex.Replace(t, @"\s+", "");
            return Regex.IsMatch(t, "^[0-9A-Fa-f]+$") ? t.ToLowerInvariant() : "";
        }

        public static string KindOf(string hex)
        {
            switch (hex.Length) { case 32: return "MD5"; case 40: return "SHA-1"; case 64: return "SHA-256"; case 128: return "SHA-512"; default: return null; }
        }

        public static string Of(string path, string kind)
        {
            using (HashAlgorithm h = kind == "MD5" ? (HashAlgorithm)MD5.Create() : kind == "SHA-1" ? SHA1.Create() : kind == "SHA-512" ? (HashAlgorithm)SHA512.Create() : SHA256.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                return string.Concat(h.ComputeHash(f).Select(b => b.ToString("x2")));
        }

        // (match, the kind, what the file's is, a message for him)
        public static (bool ok, string kind, string actual, string say) Verify(string path, string typed)
        {
            string want = Clean(typed);
            string kind = KindOf(want);
            if (kind == null) return (false, null, null, "That doesn't look like a checksum. Paste the MD5, SHA-1, SHA-256 or SHA-512 the site shows.");
            if (!File.Exists(path)) return (false, kind, null, "The file isn't there any more.");
            string got;
            try { got = Of(path, kind); } catch (Exception ex) { return (false, kind, null, "Refill couldn't read the file: " + ex.Message); }
            return got == want
                ? (true, kind, got, "It matches. The file is exactly what the site published (" + kind + ").")
                : (false, kind, got, "It doesn't match. The file may be damaged or not the one the site meant, so don't open it. Try downloading it again.");
        }
    }

    // a summary of what came down: today, this week, all the list holds
    static class DlStats
    {
        public static (int files, long bytes) Since(IEnumerable<DlItem> items, DateTime fromUtc)
        {
            var done = items.Where(x => x.State == "done" && x.Kind != "gallery" && x.Kind != "debrid" && x.Kind != "qbit" && (x.Finished == DateTime.MinValue ? x.Added : x.Finished) >= fromUtc).ToList();
            return (done.Count, done.Sum(x => Math.Max(0, x.Size)));
        }

        // the Stats page: today, this week, this month and all the list holds, as bars by size
        public static List<(string label, long value, string text)> Bars(IEnumerable<DlItem> items, DateTime nowLocal)
        {
            var list = items.ToList();
            var rows = new List<(string, long, string)>();
            var all = Since(list, DateTime.MinValue);
            if (all.files == 0) return rows;
            int back = ((int)nowLocal.DayOfWeek + 6) % 7;
            foreach (var (name, from) in new[] { ("Today", nowLocal.Date), ("This week", nowLocal.Date.AddDays(-back)), ("This month", new DateTime(nowLocal.Year, nowLocal.Month, 1)), ("In the list", DateTime.MinValue) })
            {
                var x = Since(list, from == DateTime.MinValue ? DateTime.MinValue : from.ToUniversalTime());
                rows.Add((name + ", " + x.files + (x.files == 1 ? " file" : " files"), x.bytes, x.bytes > 0 ? Fmt.Bytes(x.bytes) : "0 B"));
            }
            return rows;
        }

        public static string Line(IEnumerable<DlItem> items, DateTime nowLocal)
        {
            var list = items.ToList();
            var today = Since(list, nowLocal.Date.ToUniversalTime());
            int back = ((int)nowLocal.DayOfWeek + 6) % 7;   // the week starts on Monday
            var week = Since(list, nowLocal.Date.AddDays(-back).ToUniversalTime());
            var all = Since(list, DateTime.MinValue);
            if (all.files == 0) return "";
            string Part(string when, (int files, long bytes) x) => when + " " + x.files + (x.files == 1 ? " file" : " files") + (x.bytes > 0 ? ", " + Fmt.Bytes(x.bytes) : "");
            var parts = new List<string> { Part("Today", today), Part("this week", week) };
            if (all.files != week.files) parts.Add(Part("in the list", all));
            return string.Join(" · ", parts);
        }
    }

    // "When the queue finishes" (power-up): a one-time choice on the Downloads page; the watcher does it once nothing's left
    static class WhenDone
    {
        public static string FilePath => Path.Combine(Paths.DataDir, "whendone.txt");
        public static readonly string[] Choices = { "nothing", "sleep", "shutdown" };

        public static string Get()
        {
            try { if (File.Exists(FilePath)) { string v = File.ReadAllText(FilePath).Trim(); if (Choices.Contains(v)) return v; } } catch (Exception hid) { Log.Hidden(hid); }
            return "nothing";
        }

        public static void Set(string v)
        {
            try
            {
                if (v == null || v == "nothing" || !Choices.Contains(v)) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllText(FilePath, v, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Write("when done: " + ex.Message); }
        }

        public static string Label(string v) => v == "sleep" ? "Put the PC to sleep" : v == "shutdown" ? "Shut down the PC" : "Do nothing";

        // the watcher calls this each tick: true once when downloads were running and now nothing is left (and something's set)
        static bool wasBusy;
        public static string Due(List<DlItem> list)
        {
            // paused ones and torrents waiting for a pick still count: Pause all (or the low disk pause) must never sleep or shut down the PC
            bool busy = list.Any(x => x.Unfinished) || ConvertHook.Running;
            string v = Get();
            if (v == "nothing") { wasBusy = busy; return null; }
            if (busy) { wasBusy = true; return null; }
            if (!wasBusy) return null;
            wasBusy = false;
            // only when the queue really finished (something just landed), not when it was all cancelled or cleared
            // (a torrent handed to qBittorrent hasn't landed: qBittorrent is still fetching it, so it never counts here)
            if (!list.Any(x => x.State == "done" && x.Kind != "qbit" && x.Finished > DateTime.UtcNow.AddMinutes(-10)) && ConvertHook.LastEnded < DateTime.UtcNow.AddMinutes(-10)) return null;
            Set("nothing");   // one time only
            return v;
        }
        // put off because something new came: due again when that is done
        public static void Again(string v) { if (Get() == "nothing") Set(v); wasBusy = true; }
        public static void ResetForTest() => wasBusy = false;
    }

    // the browser extension leaves some downloads to the browser: sites he listed, and small files
    static class BrowserKeeps
    {
        public static List<string> ParseSites(string text)
        {
            var list = new List<string>();
            foreach (var raw in (text ?? "").Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string h = raw.Trim().ToLowerInvariant();
                if (Uri.TryCreate(h.Contains("://") ? h : "https://" + h, UriKind.Absolute, out var u)) h = u.Host;
                if (h.StartsWith("www.")) h = h.Substring(4);
                h = h.Trim('.');
                if (h.Length > 0 && h.Contains('.') && !list.Contains(h)) list.Add(h);
            }
            return list;
        }

        static string Host(string url) => Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";
        static bool On(string host, string site) => host.Length > 0 && (host == site || host.EndsWith("." + site));

        public static bool Keeps(Settings st, string url, string referer, long size)
        {
            if (st == null) return false;
            if (st.DlChromeUnderMB > 0 && size > 0 && size < st.DlChromeUnderMB * 1048576L) return true;
            string a = Host(url), b = Host(referer);
            return st.DlSkipSites.Any(s => On(a, s) || On(b, s));
        }
    }
}
