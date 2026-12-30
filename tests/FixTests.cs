using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using Refill;

// the 2026-12-23 fixes and features
static partial class Test
{
    static void FixAndFeatureTests()
    {
        string r = Path.Combine(root, "fixes"), old = Paths.DataDir;
        Directory.CreateDirectory(r);
        Paths.DataDir = Path.Combine(r, "data"); Directory.CreateDirectory(Paths.DataDir);
        try
        {
            Check(VideoQueue.Stem("iOS 18.2 is here", ".mp4") == "iOS 18.2 is here" && VideoQueue.Stem("Mr. Beast vs. the world", ".mp4") == "Mr. Beast vs. the world" && VideoQueue.Stem("clip.mp4", ".mkv") == "clip", "video names keep their dots");

            bool threw = false; try { DebridClient.Passing(429, "{}"); } catch (HttpRequestException) { threw = true; }
            bool page = false; try { DebridClient.Passing(200, "<html>"); } catch (HttpRequestException) { page = true; }
            Check(threw && page && DebridClient.Passing(503, "{\"error_code\":19}").StatusCode == 503 && DebridClient.Passing(204, "").StatusCode == 204, "debrid: a rate limit or gateway page is passing, a real answer isn't");

            string pdf = Path.Combine(r, "report.pdf"); File.WriteAllText(pdf, "<!DOCTYPE html><html>sign in</html>");
            string htm = Path.Combine(r, "page.html"); File.WriteAllText(htm, "<!DOCTYPE html>");
            Check(Downloads.IsWebPageInstead(pdf) && !Downloads.IsWebPageInstead(htm), "a web page saved under a file's name is noticed");

            Check(Downloads.Passing("6", "") && Downloads.Passing("22", "The response status is not successful. status=503") && Downloads.Passing("1", "Got EOF from the server.") && !Downloads.Passing("3", "") && !Downloads.Passing("22", "status=403") && !Downloads.Passing("9", ""), "only passing failures are tried again");

            // aria2's own words for a network that can't be reached, and for a refused connection (code 1, its catch-all)
            string gone = "Network problem has occurred. cause:A socket operation was attempted to an unreachable network.", no = "Network problem has occurred. cause:No connection could be made because the target machine actively refused it.";
            Check(Downloads.Passing("1", gone) && Downloads.Passing("1", no) && !Downloads.Passing("1", "SSL/TLS handshake failure: certificate problem, connection closed") && !Downloads.Passing("24", "") && !Downloads.Passing("22", "status=404"), "retry: a network that can't be reached is tried again, a bad certificate, a sign-in or a 404 isn't");
            var lost = new DlItem { Id = "u", Url = "https://www.pinterest.com/a.jpg", Kind = "file", Name = "a.jpg", State = "error" };
            Check(Downloads.Friendly("1", gone, "pinterest.com") == "Couldn't reach pinterest.com. Check your connection, then Retry.", "retry: said in plain words when it gives up", Downloads.Friendly("1", gone, "pinterest.com"));
            Check(Downloads.TryLater(lost, "1", gone) && System.Text.RegularExpressions.Regex.IsMatch(Downloads.Describe(lost), @"^Couldn't reach pinterest\.com\. Trying again in \d+ s\.$"), "retry: the row says why and when", Downloads.Describe(lost));
            var clip = new DlItem { Id = "v", Url = "https://example.com/v", Kind = "video", State = "active" }; int vt = 0; while (vt < 50 && Downloads.VideoLater(clip)) vt++;
            Check(vt == Downloads.RetryWaits.Length && VideoGrab.Explain("ERROR: Unable to download webpage: <urlopen error>", "x.com", false).EndsWith(Downloads.ThenRetry), "retry: a video too, and it gives up in the end", vt.ToString());

            var noon = new DateTime(2026, 1, 5, 12, 0, 0);
            Check(Downloads.ParseStart("02:00", noon) == new DateTime(2026, 1, 6, 2, 0, 0) && Downloads.ParseStart("11:30 pm", noon) == new DateTime(2026, 1, 5, 23, 30, 0) && Downloads.ParseStart("soon", noon) == null, "start at: the next time the clock shows it");
            var it = DlItem.Unpack(new DlItem { Id = "s1", StartAt = new DateTime(2026, 1, 6, 2, 0, 0, DateTimeKind.Utc), Tries = 3, TriedAt = 9 }.Pack());
            Check(it.StartAt.Hour == 2 && it.Tries == 3 && it.TriedAt == 9, "start time and retry count are saved");

            var st = new Settings { FilesRoot = Path.Combine(r, "Files") };
            var e = new Engine(st, new History(), new Snapshot());
            Check(e.Preview("invoice.pdf").StartsWith("Goes to ") && e.Preview("x.part").StartsWith("Waits") && e.Preview("a\\b.pdf").StartsWith("Type just"), "try a file name", e.Preview("invoice.pdf"));
            st.NeverTouch.Add("*.pdf");
            Check(e.Preview("invoice.pdf").StartsWith("Stays"), "try a file name: never touch wins");
            string kept = Path.Combine(r, "a.pdf"); File.WriteAllText(kept, "x");
            Check(e.SafetyBlock(kept) == "on your never-touch list", "sort it anyway: never-touch still holds");

            string watched = Path.Combine(r, "watched"); Directory.CreateDirectory(watched);
            string was = Path.Combine(watched, "old.txt"); File.WriteAllText(was, "old");
            var snap = new Snapshot(); snap.Take(watched);
            string now = Path.Combine(watched, "renamed.txt"); File.Move(was, now);
            Check(snap.IsOld(new FileInfo(now)), "a renamed old file stays old");

            Check(BugReport.Clean("see https://user:pw@host.com/a?token=1 and magnet:?xt=urn:btih:abc") == "see https://host.com/… and magnet:(removed)", "report: links and magnets are cut");
            File.WriteAllText(Paths.SettingsFile, "debridkey=SECRET\ndltoken=SECRET\ntheme=oled\n");
            string report = BugReport.Build("9.9.9");
            Check(!report.Contains("SECRET") && report.Contains("theme=oled") && report.Contains("Refill 9.9.9"), "report: no keys or codes");

            string zip = Path.Combine(r, "b.zip");
            Check(Backup.Save(zip) == null && File.Exists(zip), "back up writes a zip");
            File.WriteAllText(Paths.SettingsFile, "theme=light\n");
            Check(Backup.Prepare(zip) == null && File.ReadAllText(Paths.SettingsFile).Contains("light"), "restore waits for the next start");
            Check(Backup.ApplyPending() && File.ReadAllText(Paths.SettingsFile).Contains("oled") && File.Exists(Paths.SettingsFile + ".before-restore") && !Backup.ApplyPending(), "restore goes in once, keeping what was there");
            File.WriteAllText(zip, "not a zip");
            Check(Backup.Prepare(zip) != null, "restore refuses another file");

            var day = new DateTime(2026, 1, 5);
            Check(UpdateCheck.Due("2.2.1", day, () => "v2.3.0") == "2.3.0" && UpdateCheck.Due("2.2.1", day.AddHours(2), () => "v2.4.0") == null && UpdateCheck.Due("2.2.1", day.AddDays(2), () => "v2.3.0") == null && UpdateCheck.Known("2.2.1") == "2.3.0" && UpdateCheck.Known("2.3.0.0") == null, "new version: asked once a day, told once");

            string folder = Path.Combine(r, "torrent"); Directory.CreateDirectory(Path.Combine(folder, "sub"));
            string half = Path.Combine(folder, "sub", "half.bin"), his = Path.Combine(folder, "his.txt");
            File.WriteAllText(half, "x"); File.WriteAllText(his, "x"); File.WriteAllText(folder + ".aria2", "x");
            Downloads.DeleteTorrentFolder(folder, new System.Collections.Generic.List<string> { half });
            Check(!File.Exists(half) && File.Exists(his) && !File.Exists(folder + ".aria2"), "cancel a torrent: only its own files go");
            Directory.CreateDirectory(Path.GetDirectoryName(half)); File.WriteAllText(half, "x"); File.WriteAllText(folder + ".aria2", "x");
            using (File.Open(half, FileMode.Open, FileAccess.Read, FileShare.None))
                Downloads.DeleteTorrentFolder(folder, new System.Collections.Generic.List<string> { half });
            Check(File.Exists(half) && File.Exists(folder + ".aria2"), "cancel a torrent: a half file held open keeps the marker, so it is never sorted as finished");

            string wanted = Path.Combine(r, "out.pdf");
            var first = Claim.Try(wanted);
            Check(first != null && Claim.Try(wanted) == null, "a file being written is claimed once");
            first?.Dispose();
            var again = Claim.Try(wanted);
            Check(again != null, "a finished claim is free again");
            again?.Dispose();

            // two conversions of the same name starting together get different outputs
            var plan = Planner.Make("docx", "pdf");
            if (plan != null)
            {
                // a folder of its own: report.pdf above takes the name on Windows
                string doc = Path.Combine(r, "names", "Report.docx"); Directory.CreateDirectory(Path.GetDirectoryName(doc));
                string one = Converter.ClaimOutput(doc, plan, out var c1), two = Converter.ClaimOutput(doc, plan, out var c2);
                Check(one.EndsWith("Report.pdf") && two.EndsWith("Report (2).pdf"), "two conversions never pick one name", one + " " + two);
                c1.Dispose(); c2.Dispose();
            }

            Check(Downloads.CanFreshen(new DlItem { Remote = "rd:https://real-debrid.com/d/x" }) && Downloads.CanFreshen(new DlItem { Remote = "tb:1:2" }) && !Downloads.CanFreshen(new DlItem { Remote = "5" }), "an old TorBox or Real-Debrid link can be renewed");

            var was0 = Downloads.FreeBytes;
            try
            {
                Downloads.FreeBytes = d => 10L << 20;
                var big = new DlItem { Id = "big", Name = "big.iso", Kind = "file", State = "active", Gid = "g", Size = 1L << 30, Dir = r };
                var fits = new DlItem { Id = "fits", Name = "small.zip", Kind = "file", State = "active", Gid = "h", Size = 1 << 20, Dir = r };
                string warn = Downloads.DiskGuard(new Settings { DlMinFreeMB = 0 }, new System.Collections.Generic.List<DlItem> { big, fits });
                Check(warn != null && warn.StartsWith("big.iso") && big.State == "paused" && fits.State == "active", "a download that can't fit is paused and named", warn);
            }
            finally { Downloads.FreeBytes = was0; }

            var before = DateTime.UtcNow.AddSeconds(-5);
            Check(!Mcp.ExitAsked(before), "the Claude hook-up stays until asked");
            Mcp.AskToExit();
            Check(Mcp.ExitAsked(before) && !Mcp.ExitAsked(DateTime.UtcNow.AddSeconds(5)), "--exit reaches the Claude hook-up, only one that was running");
        }
        finally { Paths.DataDir = old; }
    }
}
