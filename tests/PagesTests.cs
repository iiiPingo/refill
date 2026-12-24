using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// Round 2: Folders, Rules, Stats and the drive page
static partial class Test
{
    static void PagesTests()
    {
        // ---- what a folder was last sorted and how many files it holds
        string dir = Path.Combine(root, "pages"), inbox = Path.Combine(dir, "inbox");
        Directory.CreateDirectory(inbox);
        var t1 = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        MoveRecord Rec(DateTime when, string from, MoveState state = MoveState.Done, string op = "") => new MoveRecord { When = when, From = from, State = state, Op = op, To = from };
        var recs = new List<MoveRecord>
        {
            Rec(t1, Path.Combine(inbox, "a.txt")),
            Rec(t1.AddDays(1), Path.Combine(inbox, "b.txt")),
            Rec(t1.AddDays(2), Path.Combine(inbox, "c.txt"), MoveState.Undone),
            Rec(t1.AddDays(3), Path.Combine(inbox, "d.txt"), op: "copy"),
            Rec(t1.AddDays(4), Path.Combine(inbox, "deeper", "e.txt")),
        };
        Check(FolderFacts.LastSorted(recs, inbox) == t1.AddDays(1), "pages: last sorted is the newest real move out of that folder", "" + FolderFacts.LastSorted(recs, inbox));
        Check(FolderFacts.LastSorted(recs, Path.Combine(dir, "other")) == null, "pages: nothing sorted, no date");
        File.WriteAllText(Path.Combine(inbox, "one.txt"), "x");
        var counts = FolderFacts.Count(new[] { inbox, Path.Combine(dir, "not-there") });
        Check(counts[inbox] == 1 && counts[Path.Combine(dir, "not-there")] == 0, "pages: files are counted, a missing folder holds none");

        // ---- cloud drives: no bar, no walk
        const long G = 1L << 30;
        Check(DriveScans.LooksCloud("Google Drive", "FAT32", 900 * G, 100 * G, 900 * G, 100 * G, false), "drives: Google Drive is a cloud drive");
        Check(DriveScans.LooksCloud("", "FAT32", 900 * G, 100 * G, 900 * G, 100 * G, false), "drives: a FAT32 twin of C: is a cloud drive");
        Check(!DriveScans.LooksCloud("Games", "NTFS", 900 * G, 100 * G, 900 * G, 100 * G, false) && !DriveScans.LooksCloud("USB", "FAT32", 64 * G, 10 * G, 900 * G, 100 * G, false)
              && !DriveScans.LooksCloud("Xbox Games", "NTFS", G, G, 2 * G, G, false) && !DriveScans.LooksCloud("OneDrive", "NTFS", G, G, G, G, true), "drives: real drives and C: itself are not");
        Check(MainWindow.CloudLine("G:\\", "Google Drive (G:)").Cloud, "drives: its tile says so");

        // ---- the pages themselves
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        st.Rules.Add(new Rule { BySite = true, Pattern = "nexusmods.com", Kind = Kind.Archives });
        st.NeverTouch.Add("*invoice*");
        st.Watch.Add(inbox);
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(0, 0); w.ClientSize = new Size(1200, 800);
            w.Show(); Application.DoEvents();

            var sd = new StatsData { Week = 3, Month = 9, Total = 40 };
            sd.Drives.Add(MainWindow.Line("C:\\", "Local disk (C:)", 1000 * G, 400 * G, null));
            sd.Drives.Add(MainWindow.CloudLine("G:\\", "Google Drive (G:)"));
            foreach (var n in new[] { "Images", "Videos", "Audio", "Documents", "Archives", "Other" }) sd.Space.Add((n, 10, "10 MB"));

            foreach (var (page, name) in new[] { (2, "Folders"), (4, "Stats"), (5, "Rules") })
            {
                w.ShowPageForTest(page); Application.DoEvents();
                if (page == 4) { w.ShowStatsForTest(sd); Application.DoEvents(); }
                var p = w.PageForTest(page);
                foreach (int width in new[] { 1200, 800 })
                {
                    w.ClientSize = new Size(width, 800); Application.DoEvents();
                    var shown = p.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 1 && (c is FlatBtn || c is Toggle || c is PageText || c is PageLink || c is BarValue || c is Meter || c is TypeGrid || c is PageValue)).ToList();
                    var over = (from i in Enumerable.Range(0, shown.Count) from j in Enumerable.Range(i + 1, shown.Count - i - 1) where shown[i].Bounds.IntersectsWith(shown[j].Bounds) select shown[i].GetType().Name + " " + shown[i].Text + " / " + shown[j].GetType().Name + " " + shown[j].Text).Take(3).ToList();
                    Check(shown.Count > 3 && over.Count == 0, "pages: nothing overlaps on " + name + " at " + width, shown.Count + " " + string.Join("; ", over));
                    var outside = shown.Where(c => c.Right > p.ClientSize.Width).Select(c => c.GetType().Name + " " + c.Text).Take(3).ToList();
                    Check(outside.Count == 0, "pages: nothing runs off " + name + " at " + width, string.Join("; ", outside));
                }
                w.ClientSize = new Size(1200, 800); Application.DoEvents();
                Check(p.Controls.OfType<Label>().Count() == 2, "pages: " + name + " keeps its title and the line under it", "" + p.Controls.OfType<Label>().Count());
            }

            w.ShowPageForTest(5);
            Check(w.PageForTest(5).Controls.OfType<PageLink>().Count() >= 3 && w.PageForTest(5).Controls.OfType<FlatBtn>().Count(b => b.Primary) == 1, "pages: Rules has its rows and one bright button");

            // the drive page takes the cards off and hides the title; closing brings both back
            w.ShowPageForTest(4); w.ShowStatsForTest(sd); Application.DoEvents();
            var stats = w.PageForTest(4);
            w.OpenDrive(Path.GetPathRoot(dir)); Application.DoEvents();
            Check(!stats.Controls.OfType<PageText>().Any() && !w.StatsHeadShownForTest, "pages: nothing of Stats shows through the drive page");
            w.ShowStatsForTest(sd);
            Check(!stats.Controls.OfType<PageText>().Any(), "pages: a count that lands meanwhile doesn't draw over the drive page");
            w.CloseDriveForTest(); Application.DoEvents();
            Check(w.StatsHeadShownForTest, "pages: the title is back");

            // the type folder: only a name a folder can have
            Check(!w.SetTypeFolder(Kind.Images, "..") && !w.SetTypeFolder(Kind.Images, "  ") && w.SetTypeFolder(Kind.Images, @"Pictures\Saved") && st.Types[Kind.Images].Folder == @"Pictures\Saved", "pages: a type's folder is checked before it is kept", st.Types[Kind.Images].Folder);
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }
}
