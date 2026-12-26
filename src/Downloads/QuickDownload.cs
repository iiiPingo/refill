using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Quick Download window's thinking, kept apart from the window so the tests can check it.
    static class QuickDl
    {
        // the duplicate guard: the same file (same name, and same size when it's known) already where it would land,
        // in its type folder or in the folder it's downloading to. Returns that file, or null.
        public static string Duplicate(Settings st, string name, long size, string folder)
        {
            if (st == null || !st.DlDupGuard || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                name = Downloads.CleanName(name);
                if (name.Length == 0) return null;
                var dirs = new List<string>();
                if (!string.IsNullOrEmpty(folder)) dirs.Add(folder);
                if (!string.IsNullOrWhiteSpace(st.FilesRoot))
                {
                    var k = Classifier.ByExtension(name);
                    if (k != null && k != Kind.Custom) dirs.Add(st.TargetDir(k.Value));
                    if (k == Kind.Images) { dirs.Add(st.TargetDir(Kind.Logos)); dirs.Add(st.TargetDir(Kind.PFPs)); }
                    foreach (var c in st.Custom.Where(c => c.Matches(name))) dirs.Add(st.CustomDir(c));
                }
                foreach (var d in dirs.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string p = Path.Combine(d, name);
                    var fi = new FileInfo(p);
                    if (fi.Exists && (size <= 0 || fi.Length == size)) return p;
                }
            }
            catch (Exception ex) { Log.Write("duplicate check: " + ex.Message); }
            return null;
        }

        public static string DuplicateNote(Settings st, string path)
        {
            if (path == null) return "";
            string dir = Path.GetDirectoryName(path);
            string where = Paths.Same(dir, st.DownloadDir) ? "your downloads" : Path.GetFileName(dir.TrimEnd('\\', '/'));
            return "Download again? Already in " + where + ".";   // the question first: a long folder name is what gets cut
        }

        // where Auto will put a file of this name, as far as the name alone can say (the Auto button names it); null: it can't
        public static string AutoFolder(Settings st, DlRequest r, string name)
        {
            try
            {
                if (IsTorrent(r) || r.Mode == "gallery" || string.IsNullOrWhiteSpace(name)) return null;
                if (!st.On || !Watched(st, st.DownloadDir)) return st.DownloadDir;   // nothing sorts it on
                if (string.IsNullOrWhiteSpace(st.FilesRoot) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || Classifier.IsPartial(name)) return null;
                // a rule about the website, the size or the age can't be told from the name
                if (st.Rules.Any(x => x.BySite) || st.SmartRules.Any(x => x.BySizeOrAge || x.Site.Length > 0)) return null;
                if (st.NeverTouch.Any(n => n.IndexOf('\\') < 0 && Classifier.Wildcard(n).IsMatch(name))) return st.DownloadDir;
                var rule = st.Rules.FirstOrDefault(x => Classifier.Wildcard(x.Pattern).IsMatch(name));
                if (rule != null) return (rule.Kind == Kind.Custom ? st.FindCustom(rule.Custom) != null : st.Types[rule.Kind].On) ? st.TargetDir(rule.Kind, rule.Custom) : null;
                if (st.SmartRules.Any(x => x.NameFits(name, null))) return null;
                var mine = st.Custom.FirstOrDefault(c => c.Matches(name));
                if (mine != null) return mine.On ? st.CustomDir(mine) : null;
                var kind = Classifier.ByExtension(name);
                return kind != null && kind != Kind.Custom && st.Types[kind.Value].On ? st.TargetDir(kind.Value) : null;
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }

        public const int MaxRecent = 8;

        // galleries go straight in (they have their own picker on the page); single files, hoster links and torrents ask
        public static bool Worth(Settings st, DlRequest r)
        {
            if (!st.DlQuick || r == null || r.Mode == "gallery" || r.Mode == "video") return false;
            string u = (r.Url ?? "").Trim();
            return Downloads.IsTorrent(u) || Downloads.IsWebLink(u);
        }

        public static bool IsTorrent(DlRequest r) => Downloads.IsTorrent((r.Url ?? "").Trim());

        // the name the box starts with, tidied as Settings says (he sees it and can change it)
        public static string Suggest(DlRequest r, Settings st, string fromSite = null)
        {
            string n = fromSite ?? StartName(r);
            return IsTorrent(r) || r.Mode == "gallery" ? n : NameTidy.Tidy(st, n, NameTidy.SiteOf(r), DateTime.Now);
        }

        public static string StartName(DlRequest r)
        {
            string n = Downloads.CleanName(r.Name ?? "");
            if (n.Length > 0) return n;
            string u = (r.Url ?? "").Trim();
            if (Downloads.IsMagnet(u)) return Downloads.MagnetName(u);
            if (File.Exists(u)) { string inside = Downloads.IsTorrent(u) ? TorrentGet.NameOfFile(u) : ""; return inside.Length > 0 ? inside : Path.GetFileNameWithoutExtension(u); }
            return Downloads.NameFromUrl(u);
        }

        // where it comes from, in a few words: "Browser · example.com"
        public static string Source(DlRequest r)
        {
            string u = (r.Url ?? "").Trim();
            // the site as people say it: blackboard.com, not prod01-euc1-xythos.prod.files.blackboard.com
            string where = Downloads.IsMagnet(u) ? "Magnet link" : File.Exists(u) ? "Torrent file" : Downloads.SiteName(u);
            string from = (r.Source ?? "").Trim();
            return from.Length > 0 && !string.Equals(from, where, StringComparison.OrdinalIgnoreCase) ? from + " · " + where : where;
        }

        // how it will be fetched: through the debrid service, on this PC, or straight from the site
        public static string Route(Settings st, DlRequest r)
        {
            string u = (r.Url ?? "").Trim();
            bool torrent = Downloads.IsTorrent(u);
            string tr = torrent ? Downloads.TorrentRoute(st, r.Mode) : "";
            if (tr == "qbit") return "Opens in qBittorrent";
            if (tr == "debrid") return "Through " + DebridClient.ProviderDisplayName(st.Debrid);
            if (torrent) return "Torrent on this PC, others can see your IP";
            if (st.HasDebrid && st.DlHosters && r.Mode != "file" && DebridClient.IsHoster(u, st.Debrid)) return "Unlocked with " + DebridClient.ProviderDisplayName(st.Debrid);
            return "";
        }

        public static List<string> Recent(Settings st) =>
            (st.DlRecent ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).Take(MaxRecent).ToList();

        // the folder buttons: the downloads folder first, then recent folders that still exist (no repeats)
        public static List<string> Folders(Settings st, int max = 4)
        {
            var list = new List<string> { st.DownloadDir };
            foreach (var d in Recent(st))
            {
                if (list.Count >= max) break;
                if (list.Any(x => Paths.Same(x, d))) continue;
                try { if (!Directory.Exists(d)) continue; } catch { continue; }
                list.Add(d);
            }
            return list;
        }

        // the list under the arrow beside Download: the downloads folder, then recent folders that still exist, newest first
        public static List<string> SaveSpots(Settings st) => Folders(st, MaxRecent + 1);

        // the recent list with this folder at the front (the downloads folder itself isn't "recent")
        public static string Remember(string recent, string dir, string downloads)
        {
            var list = (recent ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            dir = (dir ?? "").Trim().Replace("|", "");
            if (dir.Length == 0 || Paths.Same(dir, downloads)) return string.Join("|", list.Take(MaxRecent));
            list.RemoveAll(x => Paths.Same(x, dir));
            list.Insert(0, dir);
            return string.Join("|", list.Take(MaxRecent));
        }

        // the small window asks "Unzip when done" for a zip, 7z or rar (by the name it will get) when Settings says Ask every time
        public static bool AsksUnzip(Settings st, DlRequest r, string name)
        {
            if (st == null || r == null || st.DlUnzipMode != "ask" || IsTorrent(r) || r.Mode == "gallery") return false;
            string n = (name ?? "").Trim();
            return Unpack.IsArchive(n.Length > 0 ? n : StartName(r));
        }

        public static bool Watched(Settings st, string dir) => st.WatchedFolders().Any(w => Paths.Same(w, dir));

        public static string Short(string dir)
        {
            string n = Path.GetFileName((dir ?? "").TrimEnd('\\', '/'));
            return n.Length > 0 ? n : dir;
        }

        // the request as the window leaves it
        public static DlRequest Build(DlRequest r, string name, string dir, bool sort, bool paused, Settings st)
        {
            var o = new DlRequest
            {
                Url = r.Url, Referer = r.Referer, Cookie = r.Cookie, Agent = r.Agent, Source = r.Source, Mode = r.Mode, Title = r.Title,
                Images = r.Images, Paused = paused, NoSort = !sort, SizeHint = r.SizeHint, Temp = r.Temp, UnzipPick = r.UnzipPick ?? "", ConvertTo = r.ConvertTo ?? "",
                Dir = Paths.Same(dir, st.DownloadDir) ? "" : dir,
            };
            string clean = Downloads.CleanName(name ?? "");
            // a file keeps its type when only the name part was changed
            string ext = Path.GetExtension(StartName(r));
            if (clean.Length > 0 && ext.Length > 0 && !IsTorrent(r) && !clean.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && Path.GetExtension(clean).Length == 0) clean += ext;
            o.Name = IsTorrent(r) ? (r.Name ?? "") : clean;
            o.Named = !IsTorrent(r);
            return o;
        }

        // saves the folder as recent (another window or the watcher may have saved settings since)
        public static void SaveRecent(string dir)
        {
            try
            {
                bool saved = false;
                Settings.Change(st =>
                {
                    string next = Remember(st.DlRecent, dir, st.DownloadDir);
                    if (next == st.DlRecent) return false;
                    st.DlRecent = next;
                    return saved = true;
                });
                if (!saved) return;
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the window's own choices, kept in settings.ini: the remembered folder ("" = off) and staying on top
        public static void SaveWindowChoice(string folder, bool pin)
        {
            try
            {
                bool saved = false;
                Settings.Change(st =>
                {
                    if (st.DlQuickFolder == (folder ?? "") && st.DlQuickPin == pin) return false;
                    st.DlQuickFolder = folder ?? ""; st.DlQuickPin = pin;
                    return saved = true;
                });
                if (!saved) return;
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the corners it can open in (Settings > Downloads), and where it goes in one of them on a screen's working area
        public static readonly string[] Corners = { "top-left", "top", "top-right", "bottom-left", "bottom", "bottom-right" };
        public static Point CornerSpot(Rectangle wa, Size size, string corner, int margin, int stackStep)
        {
            bool left = corner == "top-left" || corner == "bottom-left", top = corner == "top-left" || corner == "top-right";
            top |= corner == "top";
            if (corner == "top" || corner == "bottom") return new Point(wa.Left + (wa.Width - size.Width) / 2 + stackStep, top ? wa.Top + margin + stackStep : wa.Bottom - size.Height - margin - stackStep);
            int x = left ? wa.Left + margin + stackStep : wa.Right - size.Width - margin - stackStep;
            int y = top ? wa.Top + margin + stackStep : wa.Bottom - size.Height - margin - stackStep;
            return new Point(x, y);
        }

        // the screen Refill's window was last on (the nearest one when that screen is gone); the main screen when it was never seen
        // by name first: the main window counts in real pixels on every screen, the watcher in pixels scaled for its own
        // screen, so with screens at different scales the same point can land on another screen. The name is the same in both.
        public static Rectangle HomeArea(string screenName, string mainScreenAt, IList<(Rectangle bounds, Rectangle work, string name)> screens, Rectangle primaryWork)
        {
            if (screens != null && !string.IsNullOrEmpty(screenName))
                foreach (var x in screens) if (string.Equals(x.name, screenName, StringComparison.OrdinalIgnoreCase)) return x.work;
            return HomeArea(mainScreenAt, screens?.Select(x => (x.bounds, x.work)).ToList(), primaryWork);
        }

        // a screen's name as Windows gives it (\\.\DISPLAY1); anything else is dropped
        public static string CleanScreenName(string v)
        {
            v = (v ?? "").Trim();
            return v.StartsWith(@"\\.\", StringComparison.Ordinal) && v.Length <= 64 && v.All(c => c > ' ' && c < 127) ? v : "";
        }

        public static Rectangle HomeArea(string mainScreenAt, IList<(Rectangle bounds, Rectangle work)> screens, Rectangle primaryWork)
        {
            var p = ParsePos(mainScreenAt);
            if (p == null || screens == null || screens.Count == 0) return primaryWork;
            var on = screens.Where(x => x.bounds.Contains(p.Value)).ToList();
            if (on.Count > 0) return on[0].work;
            (Rectangle bounds, Rectangle work) best = screens[0]; long bestGap = long.MaxValue;
            foreach (var x in screens)
            {
                long dx = Math.Max(0, Math.Max(x.bounds.Left - p.Value.X, p.Value.X - x.bounds.Right)), dy = Math.Max(0, Math.Max(x.bounds.Top - p.Value.Y, p.Value.Y - x.bounds.Bottom));
                if (dx * dx + dy * dy < bestGap) { bestGap = dx * dx + dy * dy; best = x; }
            }
            return best.work;
        }

        // a point kept in settings.ini as "x,y" (screen pixels; may be negative on a screen left of or above the main one)
        public static Point? ParsePos(string v)
        {
            var p = (v ?? "").Split(',');
            if (p.Length != 2) return null;
            if (!int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) || !int.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) return null;
            if (Math.Abs(x) > 100000 || Math.Abs(y) > 100000) return null;
            return new Point(x, y);
        }
        public static string FormatPos(Point p) => p.X.ToString(CultureInfo.InvariantCulture) + "," + p.Y.ToString(CultureInfo.InvariantCulture);

        // where the window opens from its saved spot. Left as it is while every part of it is on a screen (one or several);
        // cut off (a screen unplugged, another resolution or zoom), it moves fully onto the working area of the screen it's
        // most on, or the nearest one. null when there's no screen or it can't fit on that one: the usual place is used.
        public static Point? Placement(Rectangle saved, IList<Rectangle> areas)
        {
            if (areas == null || saved.Width <= 0 || saved.Height <= 0) return null;
            var list = areas.Where(a => a.Width > 0 && a.Height > 0).ToList();
            if (list.Count == 0) return null;
            long whole = (long)saved.Width * saved.Height, seen = 0;
            foreach (var a in list) { var i = Rectangle.Intersect(a, saved); if (!i.IsEmpty) seen += (long)i.Width * i.Height; }
            if (seen >= whole) return saved.Location;   // all of it shows (screens don't overlap)
            Rectangle best = list[0];
            long bestArea = -1, bestGap = long.MaxValue;
            foreach (var a in list)
            {
                var i = Rectangle.Intersect(a, saved);
                long area = i.IsEmpty ? 0 : (long)i.Width * i.Height;
                long dx = Math.Max(0, Math.Max(a.Left - saved.Right, saved.Left - a.Right)), dy = Math.Max(0, Math.Max(a.Top - saved.Bottom, saved.Top - a.Bottom));
                long gap = dx * dx + dy * dy;
                if (area > bestArea || (area == bestArea && gap < bestGap)) { best = a; bestArea = area; bestGap = gap; }
            }
            if (saved.Width > best.Width || saved.Height > best.Height) return null;
            int nx = Math.Max(best.Left, Math.Min(saved.X, best.Right - saved.Width));
            int ny = Math.Max(best.Top, Math.Min(saved.Y, best.Bottom - saved.Height));
            return new Point(nx, ny);
        }


        // the folder the window starts on: the remembered one while it still exists, else the downloads folder
        public static string StartFolder(Settings st)
        {
            string f = st.DlQuickFolder ?? "";
            try { return f.Length > 0 && Directory.Exists(f) ? f : st.DownloadDir; } catch { return st.DownloadDir; }
        }

        public static void TurnOff()
        {
            try
            {
                Settings.Change(st => { st.DlQuick = false; return true; });
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // a signed or one-time link: a real request, even for one byte, can use it up
        internal static bool MaybeOnce(string url) => System.Text.RegularExpressions.Regex.IsMatch(url ?? "", @"[?&](token|sig|signature|key|hash|md5|ticket|once|expires?|x-amz-signature)=|/(once|onetime|one-time|ticket)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        public static string NameFromDisposition(string cd)
        {
            if (string.IsNullOrEmpty(cd)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(cd, @"filename\*\s*=\s*(?:UTF-8|utf-8)''([^;]+)");
            if (m.Success) { try { return Downloads.CleanName(Uri.UnescapeDataString(m.Groups[1].Value.Trim().Trim('"'))); } catch (Exception hid) { Log.Hidden(hid); } }
            m = System.Text.RegularExpressions.Regex.Match(cd, @"filename\s*=\s*""?([^"";]+)""?");
            return m.Success ? Downloads.CleanName(m.Groups[1].Value.Trim()) : "";
        }

        public static string Size(long b) => b > 0 ? Fmt.Bytes(b) : "";
    }
}
