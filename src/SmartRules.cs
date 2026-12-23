using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Refill
{
    // A rule by size, age and type (as well as name and website), which can file into year and month folders, such as
    // Videos > 2026 > December. Kept apart from the plain "rule=" lines, so those load and behave exactly as before.
    class SmartRule
    {
        public Kind Kind;
        public string Custom;          // Kind.Custom: his type's name
        public string Only = "";       // which files: "videos images" or ".mp4 .mkv" ("" = any)
        public long MinBytes, MaxBytes;   // 0 = no limit
        public int OlderDays;          // last changed at least this many days ago (0 = any age)
        public string Dates = "";      // "" | year | month
        public string Name = "";       // wildcard like Lecture*
        public string Site = "";       // website, like youtube.com

        static readonly Dictionary<string, HashSet<string>> Words = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            { "images", Classifier.ImageExt }, { "videos", Classifier.VideoExt }, { "audio", Classifier.AudioExt },
            { "documents", Classifier.DocumentExt }, { "archives", Classifier.ArchiveExt }, { "installers", Classifier.InstallerExt },
            { "icons", Classifier.LogoExt },
        };

        // "Videos, .iso" -> "videos .iso"
        public static string CleanTypes(string text) => string.Join(" ",
            (text ?? "").Split(new[] { ' ', ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => Words.ContainsKey(t) ? t.ToLowerInvariant() : Words.ContainsKey(t + "s") ? (t + "s").ToLowerInvariant() : "." + t.TrimStart('*').TrimStart('.').ToLowerInvariant())
                .Where(t => t.Length > 1).Distinct());

        bool TypeFits(string fileName)
        {
            if (Only.Length == 0) return true;
            string e = Path.GetExtension(fileName) ?? "";
            return Only.Split(' ').Any(t => Words.TryGetValue(t, out var set) ? set.Contains(e) || t == "installers" && e.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                                                                             : e.Equals(t, StringComparison.OrdinalIgnoreCase));
        }

        public bool BySizeOrAge => MinBytes > 0 || MaxBytes > 0 || OlderDays > 0;
        // nothing says which files: then it only takes files Refill would sort anyway (never a stray .dll or settings file)
        public bool Broad => Only.Length == 0 && Name.Length == 0;

        // the parts that only need the name and the website
        public bool NameFits(string fileName, string site) =>
            TypeFits(fileName) && (Name.Length == 0 || Classifier.Wildcard(Name).IsMatch(fileName)) && (Site.Length == 0 || Zone.SiteMatches(site, Site));

        public bool Matches(string fileName, string site, long size, DateTime writtenUtc, DateTime nowUtc)
        {
            if (!NameFits(fileName, site)) return false;
            if (Broad && Classifier.ByExtension(fileName) == null && !Classifier.OtherOk(fileName)) return false;
            if (MinBytes > 0 && size < MinBytes) return false;
            if (MaxBytes > 0 && size > MaxBytes) return false;
            if (OlderDays > 0 && (nowUtc - writtenUtc).TotalDays < OlderDays) return false;
            return true;
        }

        // the folders inside the target folder: "", "2026" or "2026\December"
        public string SubFolder(DateTime written)
        {
            if (Dates == "year") return written.Year.ToString(CultureInfo.InvariantCulture);
            if (Dates == "month") return Path.Combine(written.Year.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(written.Month));
            return "";
        }

        // the year folders a dated rule made inside a type folder (the Gallery looks in them too)
        public static IEnumerable<string> YearFolders(string dir, IEnumerable<SmartRule> rules)
        {
            if (!rules.Any(r => r.Dates.Length > 0)) return new string[0];
            try { return Directory.GetDirectories(dir).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^(19|20)\d\d$") && !FileOps.IsLink(d)).ToList(); }
            catch (Exception hid) { Log.Hidden(hid); return new string[0]; }
        }

        public bool SameTarget(Rule r) => r.Kind == Kind && (Kind != Kind.Custom || string.Equals(r.Custom, Custom, StringComparison.OrdinalIgnoreCase));

        // "Videos over 500 MB, older than 30 days"
        public string Describe()
        {
            var parts = new List<string>();
            string what = Only.Length == 0 ? "Files" : string.Join(", ", Only.Split(' '));
            what = char.ToUpperInvariant(what[0]) + what.Substring(1);
            if (MinBytes > 0) parts.Add("over " + Fmt.Bytes(MinBytes));
            if (MaxBytes > 0) parts.Add("under " + Fmt.Bytes(MaxBytes));
            if (OlderDays > 0) parts.Add("older than " + OlderDays + (OlderDays == 1 ? " day" : " days"));
            if (Name.Length > 0) parts.Add("named like " + Name);
            if (Site.Length > 0) parts.Add("from " + Site);
            return what + (parts.Count > 0 ? " " + string.Join(", ", parts) : "");
        }

        // "500 MB", "1.5gb", "20" (MB when no unit); 0 for empty, -1 when it isn't a size
        public static long ParseSize(string text)
        {
            string t = (text ?? "").Trim().ToLowerInvariant().Replace(" ", "");
            if (t.Length == 0) return 0;
            var m = Regex.Match(t, @"^(\d+(?:[.,]\d+)?)(kb|mb|gb|k|m|g)?$");
            if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || n > 1e9) return -1;
            double unit = m.Groups[2].Value.StartsWith("k") ? 1024 : m.Groups[2].Value.StartsWith("g") ? 1 << 30 : 1 << 20;
            return (long)(n * unit);
        }

        // srule=<kind>|<types>|<min bytes>|<max bytes>|<days>|<dates>|<name>|<site>
        static string C(string s) => (s ?? "").Replace("|", "").Replace("\r", "").Replace("\n", "").Trim();

        public string Pack() => string.Join("|", Kind == Kind.Custom ? "Custom:" + C(Custom) : Kinds.Short(Kind), C(Only),
            MinBytes.ToString(CultureInfo.InvariantCulture), MaxBytes.ToString(CultureInfo.InvariantCulture), OlderDays.ToString(CultureInfo.InvariantCulture), Dates, C(Name), C(Site));

        public static SmartRule Unpack(string s)
        {
            var p = (s ?? "").Split('|');
            if (p.Length < 8) return null;
            var r = new SmartRule { Only = CleanTypes(p[1]), Dates = p[5] == "year" || p[5] == "month" ? p[5] : "", Name = p[6].Trim(), Site = p[7].Trim() };
            if (p[0].StartsWith("Custom:") && p[0].Length > 7) { r.Kind = Kind.Custom; r.Custom = p[0].Substring(7); }
            else if (!Kinds.TryParse(p[0], out r.Kind)) return null;
            // a limit that can't be read would widen the rule: drop the whole rule instead
            if (!long.TryParse(p[2], out r.MinBytes) || !long.TryParse(p[3], out r.MaxBytes) || !int.TryParse(p[4], out r.OlderDays)) return null;
            if (r.MinBytes < 0 || r.MaxBytes < 0 || r.OlderDays < 0) return null;
            return r;
        }
    }
}
