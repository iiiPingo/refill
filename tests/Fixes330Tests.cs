using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 3.3.0: what he found while trying it: a group's folder inside a linked one, the What's new dot, the path row
static partial class Test
{
    static void GroupLinkedTests()
    {
        var b = new GroupBox("groups-linked", false);
        try
        {
            // "Desktop files" is linked with "Let Refill organise this" off, and Refill's own folder is inside it
            string linked = Path.Combine(b.Dir, "Desktop files"); b.St.FilesRoot = Path.Combine(linked, "Refill"); Directory.CreateDirectory(b.St.FilesRoot);
            b.St.Linked.Add(new LinkedFolder { Id = "dddd44", Path = linked, Name = "Desktop files" });
            string mine = Put(linked, "my own.pdf", "x"), home = Path.Combine(b.St.FilesRoot, "ENGL 202");
            Check(new FileOps(b.E).RefillLeaves(mine, out _), "groups in a linked folder: Refill still leaves that folder alone");
            Check(b.E.GroupFolderProblem(home) == null, "groups in a linked folder: the folder it suggests itself is allowed", b.E.GroupFolderProblem(home));
            Check(b.E.GroupFolderProblem(Path.Combine(linked, "School")) == null, "groups in a linked folder: so is another one in there");
            var g = b.Save("ENGL 202", home, new Sign { Kind = SignKind.Course, Text = "ENGL 202", Hits = 3 });

            string old = GroupPdf(linked, "ENGL 202 old essay.pdf", "Essay");
            var r = Organise.Apply(new FileOps(b.E), new[] { new PlanStep { From = old, Folder = home } }, null, null, true);
            Check(r.Paths.Count == 1 && !File.Exists(old) && File.Exists(mine), "groups in a linked folder: a file he ticked moves, the others stay", r.Paths.Count + " moved");
            Check(new FileOps(b.E).Undo(r.Batch).Ok && File.Exists(old), "groups in a linked folder: Undo puts it back");

            string fresh = GroupPdf(b.Dl, "ENGL 202 essay 2.pdf", "Essay");
            var d = b.See(fresh); var m = b.E.Sort(fresh, d);
            Check(m.State == MoveState.Done && m.To.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase), "groups in a linked folder: a new download sorts itself into it", d + " " + m.To);
            Check(b.E.Undo(m.Id) == null && File.Exists(fresh), "groups in a linked folder: and Undo works for that too");
            Check(File.Exists(mine) && File.Exists(old) && b.St.Linked.Count == 1 && new FileOps(b.E).RefillLeaves(mine, out _), "groups in a linked folder: nothing else in it was touched, the switch is as it was");

            b.St.NeverTouch.Add(Path.Combine(linked, "School"));
            Check(b.E.GroupFolderProblem(Path.Combine(linked, "School", "x")) != null, "groups in a linked folder: never-touch still wins");
            Check(b.E.GroupFolderProblem(Path.Combine(b.Dir, "Pour", "x")) != null, "groups in a linked folder: so does a protected folder");
            Check(b.E.GroupFolderProblem(Path.Combine(b.Dl, "x")) is string w && w.Contains("watches"), "groups in a linked folder: not under a watched folder, that would sort them away again");

            // the window: a refused folder says all of it, has a way out, and Save waits
            foreach (float zoom in new[] { 1f, 1.5f })
            {
                var three = new[] { 1, 2, 3 }.Select(i => GroupPdf(Path.Combine(b.Dir, "bills" + zoom), "Payslip " + i + ".pdf", "salary slip")).ToList();
                using (var dlg = new GroupDialog(b.E, null, ct => b.E.Propose(three, ct), zoom))
                {
                    dlg.Show(); Until(() => dlg.ReadyForTest);
                    string at = "group window at " + zoom * 100 + "%: ";
                    List<string> Over()
                    {
                        var kids = dlg.Controls.Cast<Control>().Where(c => c.Visible && (c.Text != "" || c is SignChips || c is DarkBox)).ToList();
                        return kids.SelectMany((c, i) => kids.Skip(i + 1).Where(o => c.Bounds.IntersectsWith(o.Bounds)).Select(o => c.Text + " / " + o.Text)).Concat(kids.Where(c => c.Right > dlg.ClientSize.Width || c.Bottom > dlg.ClientSize.Height).Select(c => c.Text + " runs out")).ToList();
                    }
                    FlatBtn Button(string t) => dlg.Controls.OfType<FlatBtn>().FirstOrDefault(x => x.Visible && x.Text.StartsWith(t));
                    Check(Over().Count == 0 && Button("Save").Enabled, at + "nothing overlaps", string.Join("; ", Over()));
                    int calm = dlg.Height;
                    dlg.PickFolder(Path.Combine(b.Dl, "Payslips")); Pump(80);
                    string why = b.E.GroupFolderProblem(Path.Combine(b.Dl, "Payslips"));
                    var said = dlg.Controls.Cast<Control>().FirstOrDefault(c => c.Visible && c.Text == why);
                    Check(said != null && TextRenderer.MeasureText(why, said.Font, new Size(said.Width, 9999), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height <= said.Height + 2, at + "the whole reason is there", said?.Bounds.ToString());
                    Check(!Button("Save").Enabled && !dlg.BringForTest.Visible && Over().Count == 0, at + "Save waits and nothing says files move", string.Join("; ", Over()));
                    var fix = Button("Use ") ?? Button("Pick another");
                    Check(fix != null, at + "there is a button that fixes it");
                    fix?.PerformClickForTest(); Pump(80);
                    Check(Button("Save").Enabled && dlg.BringForTest.Visible && dlg.Height == calm && b.E.GroupFolderProblem(dlg.Group.Folder) == null, at + "and it does", dlg.Group.Folder);
                    dlg.Close();
                }
            }
            using (var f = Theme.Body(9.5f))
            {
                string longOne = "~\\Desktop\\Files\\Refill\\University\\Spring\\ENGL 202"; int wide = Ux.Wide("~\\Desktop\\Files\\Refill\\ENG", f, Ux.L);
                string cut = GroupDialog.FitPath(longOne, f, wide);
                Check(cut.EndsWith("\\ENGL 202") && cut.StartsWith("~") && Ux.Wide(cut, f, Ux.L) <= wide && GroupDialog.FitPath("~\\a", f, wide) == "~\\a", "group window: a long path keeps its last folder", cut);
            }
        }
        finally { b.Away(); }
    }

    // the Gallery's wall: the Overview, the days, rows that fill the width, and nothing that moves while pictures load
    static void WallTests()
    {
        string dir = Path.Combine(root, "wall"), share = Path.Combine(dir, "Share"), data0 = Paths.DataDir;
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir); ShapeBook.ForgetForTest();
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false, DlHistory = false };
        string Put(Kind k, string name, double hours, int w = 0, int h = 0)
        {
            string p = Path.Combine(Directory.CreateDirectory(st.TargetDir(k)).FullName, name);
            if (w > 0) using (var b = new Bitmap(w, h)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.SteelBlue); b.Save(p); } else File.WriteAllBytes(p, new byte[300]);
            var at = DateTime.UtcNow.AddHours(-hours); File.SetCreationTimeUtc(p, at); File.SetLastWriteTimeUtc(p, at); return p;
        }
        var sizes = new[] { (160, 90), (90, 160), (100, 100), (300, 60), (40, 300), (120, 90) };
        for (int i = 0; i < 40; i++) Put(i % 3 == 0 ? Kind.PFPs : Kind.Images, "p" + i + ".png", 24 * 3 + i * 40, sizes[i % 6].Item1, sizes[i % 6].Item2);
        string fresh = Put(Kind.Images, "fresh.png", .01, 160, 90), doc = Put(Kind.Documents, "Plan.docx", .02), setup = Put(Kind.Installers, "Tool.exe", .03), song = Put(Kind.Audio, "Song.mp3", .02), clip = Put(Kind.Videos, "Clip.mp4", .02);
        Directory.CreateDirectory(Path.Combine(share, "Inner")); { string a = Path.Combine(share, "Inner", "a.txt"); File.WriteAllText(a, "made up"); File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddHours(-5)); }
        st.Linked.Add(new LinkedFolder { Id = "cccc3333", Name = "Share", Path = share, Other = true });
        try
        {
            foreach (int zoom in new[] { 100, 150 })
            {
                st.Zoom = zoom; Theme.Zoom = zoom / 100f; string z = zoom + "%: ";
                var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s" + zoom + ".txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
                try
                {
                    w.NewSinceForTest = DateTime.UtcNow.AddHours(-1);
                    w.Show(); w.ClientSize = new Size(1180 * zoom / 100, 760 * zoom / 100); w.ShowPageForTest(3); w.LinkedIndexForTest.Sync = true; for (int n = 0; n < 50 && w.LinkedIndexForTest.Cards("cccc3333").Count == 0; n++) { w.LinkedIndexForTest.Refresh(); Pump(60); } w.SetGalleryView(RowView.Icons); w.RefreshGalleryForTest(); Application.DoEvents();
                    var v = w.GalleryForTest;
                    var heads = v.HeadsForTest.Select(h => h.text).ToList();
                    Check(w.GalleryShowsForTest == "all" && heads.Take(3).SequenceEqual(new[] { "New", "Your sections", "Today" }), z + "wall: the Gallery opens on the Overview: New, Your sections, then the days", string.Join(", ", heads));
                    var piles = v.Shown.Where(i => i.Pile != null).ToList();
                    Check(new[] { "images", "pfps", "videos", "audio", "documents", "installers", "link:cccc3333" }.All(k => piles.Any(p => p.Pile == k)) && !piles.Any(p => p.Pile == "archives") && piles.Last().Note == "1 folder", z + "wall: a pile for each section that has files", string.Join(", ", piles.Select(p => p.Title + " " + p.Note)));

                    var wrong = new List<string>();
                    foreach (string pill in new[] { "all", "images", "documents", "link:cccc3333" })
                        foreach (var view in new[] { RowView.Icons, RowView.Tiles, RowView.Details })
                            foreach (int wide in new[] { 1180, 760, 1700 })
                            {
                                w.GalleryFilterForTest(pill); w.SetGalleryView(view); w.ClientSize = new Size(wide * zoom / 100, 700 * zoom / 100); Application.DoEvents();
                                string what = pill + " " + view + " " + wide + ": ";
                                var at = Enumerable.Range(0, v.Shown.Count).Select(i => (i, r: v.CellRectForTest(i))).Where(x => x.r.Width > 0).ToList();
                                for (int i = 0; i < at.Count; i++)
                                {
                                    if (at[i].r.Right > v.Width || at[i].r.X < 0) wrong.Add(what + "past the edge");
                                    for (int j = i + 1; j < at.Count && j < i + 40; j++) if (at[i].r.IntersectsWith(at[j].r)) wrong.Add(what + i + " on " + j);
                                    if (v.Shown[at[i].i].Pile == null && (!at[i].r.Contains(v.BinForTest(at[i].i)) || !at[i].r.Contains(v.TickForTest(at[i].i)) || !v.Shown[at[i].i].Folder && v.BinForTest(at[i].i).IntersectsWith(v.TickForTest(at[i].i)))) wrong.Add(what + "a button out of place on " + i + " " + at[i].r);
                                    foreach (var h in v.HeadsForTest) if (at[i].r.IntersectsWith(new Rectangle(0, h.y, v.Width, h.h)) && v.Down == 0) wrong.Add(what + h.text + " under " + i);
                                }
                                var hid = Enumerable.Range(0, v.Shown.Count).Where(i => v.CellRectForTest(i).Width <= 0 && !v.Shown[i].Twice && !Enumerable.Range(0, i).Any(k => v.Shown[k].Path == v.Shown[i].Path && v.CellRectForTest(k).Width > 0)).ToList(); if (hid.Count > 0 && w.FolderSwitchForTest(pill)) wrong.Add(what + hid.Count + " files aren't shown");
                            }
                    Check(wrong.Count == 0, z + "wall: nothing overlaps, leaves the page or goes missing, in three views and widths", string.Join("; ", wrong.Distinct().Take(6)));

                    w.GalleryFilterForTest("images"); w.SetGalleryView(RowView.Icons); w.ClientSize = new Size(1180 * zoom / 100, 700 * zoom / 100); Application.DoEvents();
                    var rows = Enumerable.Range(0, v.Shown.Count).Select(i => v.CellRectForTest(i)).GroupBy(r => r.Y).Select(g => g.ToList()).ToList();
                    int right = rows.Max(r => r.Last().Right);
                    Check(rows.Count(r => r.Last().Right == right) >= 1 && rows.All(r => r.Select(x => x.Height).Distinct().Count() == 1) && v.MarksForTest.Count > 0, z + "wall: full rows end together, one height each, with dates beside the scroll bar", rows.Count + " rows, " + v.MarksForTest.Count + " dates");
                    var before = Enumerable.Range(0, v.Shown.Count).Select(i => v.CellRectForTest(i)).ToList();
                    using (var b = new Bitmap(v.Width, v.Height)) for (int i = 0; i < 12; i++) { v.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); Pump(60); }
                    Check(v.ThumbsForTest > 3 && before.SequenceEqual(Enumerable.Range(0, v.Shown.Count).Select(i => v.CellRectForTest(i))), z + "wall: nothing moves while the pictures load", v.ThumbsForTest + " loaded");

                    // a preview made for a small card (Starred, Tiles) isn't stretched over a row of the wall: it is made again
                    string late = Put(Kind.PFPs, "late" + zoom + ".png", .01, 900, 900);
                    w.SetGalleryView(RowView.Tiles); w.GalleryFilterForTest("pfps");
                    using (var b = new Bitmap(v.Width, v.Height)) for (int i = 0; i < 12; i++) { v.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); Pump(60); }
                    int coarse = v.SmallForTest; w.SetGalleryView(RowView.Icons);
                    Check(coarse > 0 && v.SmallForTest == 0, z + "wall: a preview made for a small card is made again for a row", coarse + " small, then " + v.SmallForTest);
                    File.Delete(late); w.RefreshGalleryForTest();

                    if (zoom == 100)
                    {
                        w.GalleryClickForTest("pile:documents");
                        Check(w.GalleryShowsForTest == "documents" && v.Shown.Single().Path == doc && w.MoreChipForTest.Text == "Documents" && w.PasteDirForTest == st.TargetDir(Kind.Documents), "wall: a pile opens its section, and the arrow carries its name", w.MoreChipForTest.Text);
                        w.GalleryFilterForTest("all"); w.GalleryRouteForTest = null; w.GalleryClickForTest(setup);
                        Check(w.GalleryRouteForTest == "folder", "wall: a click never starts an installer", w.GalleryRouteForTest);
                        v.PickAll();
                        Check(v.Picked.All(p => p.Pile == null) && v.Picked.Count == v.Shown.Where(x => x.Pile == null).Select(x => x.Path).Distinct().Count(), "wall: Select all takes every file once and no pile");
                        v.ClearPicked(); int last = -1; for (int i = 0; i < v.Shown.Count; i++) if (v.Shown[i].Twice) last = i;
                        v.LookedAt(v.Shown[v.Shown.Count - 1].Path);
                        v.KeyForTest(System.Windows.Forms.Keys.Home); var seen = new HashSet<string>(); for (int i = 0; i < v.Shown.Count; i++) { foreach (var c in v.Chosen()) seen.Add(c.Path); v.KeyForTest(System.Windows.Forms.Keys.Right); }
                        Check(seen.Count == v.Shown.Select(x => x.Path).Distinct().Count(), "wall: the arrow keys reach everything, across the days", seen.Count + " of " + v.Shown.Select(x => x.Path).Distinct().Count());
                        using (var m = w.GalleryMenuForTest(piles[0])) Check(m != null && m.Items[0].Text == "Open Images" && !m.Items.Cast<ToolStripItem>().Any(x => x.Text == "Delete"), "wall: a pile's menu is about its section");
                        w.NewSinceForTest = DateTime.UtcNow.AddHours(1); w.RefreshGalleryForTest();
                        Check(v.HeadsForTest[0].text == "Your sections", "wall: with nothing new there is no New");
                        // kept online only: its size isn't read and the file isn't opened
                        string cloud = Put(Kind.Images, "cloud.png", .001, 77, 200); File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);
                        w.RefreshGalleryForTest(); var it = v.Shown.First(x => x.Path == cloud); ShapeBook.Read(it);
                        Check(!ShapeBook.Get(it, out _), "wall: a picture kept online isn't opened for its size"); File.SetAttributes(cloud, FileAttributes.Normal); File.Delete(cloud);
                        // 5,000
                        var many = Enumerable.Range(0, 5000).Select(i => new GalleryItem { Path = "Q:\\none\\" + i + ".png", Size = i, When = DateTime.UtcNow.AddHours(-i) }).ToList();
                        foreach (var x in many) ShapeBook.Learn(x, .8f + x.Size % 9 * .15f);
                        var clock = System.Diagnostics.Stopwatch.StartNew(); v.SetItems(many, GalleryFlow.Section); v.CellRectForTest(0); long lay = clock.ElapsedMilliseconds;
                        using (var b = new Bitmap(v.Width, v.Height)) { v.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); clock.Restart(); for (int i = 0; i < 20; i++) { v.Down = i * 900; v.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); } }
                        Check(lay < 400 && clock.ElapsedMilliseconds / 20 < 40, "wall: 5,000 files are laid out and drawn quickly", lay + " ms to lay out, " + clock.ElapsedMilliseconds / 20 + " ms a frame");
                    }
                }
                finally { try { w.Close(); w.Dispose(); } catch { } }
            }
        }
        finally { Theme.Zoom = 1; Paths.DataDir = data0; ShapeBook.ForgetForTest(); }
    }

    static void FolderArtTests()
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "folder-art")).FullName;
        string At(string name, int days) { string p = Path.GetFullPath(Path.Combine(dir, name)); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, "x"); var t = DateTime.UtcNow.AddDays(-days); File.SetCreationTimeUtc(p, t); File.SetLastWriteTimeUtc(p, t); return p; }
        At("Mixed/old.txt", 9); string a = At("Mixed/a.docx", 3), b = At("Mixed/b.zip", 2), c = At("Mixed/c.mp3", 1); At("Mixed/half.crdownload", 0);
        string deep = At("Only folders/Term/plan.docx", 1); Directory.CreateDirectory(Path.Combine(dir, "Empty"));
        List<string> New(string d) => FolderListing.Newest(new DirectoryInfo(Path.Combine(dir, d)), System.Threading.CancellationToken.None);
        Check(New("Mixed").SequenceEqual(new[] { c, b, a }), "folder: its three newest files, of any kind, nothing half downloaded", string.Join(", ", New("Mixed").Select(Path.GetFileName)));
        Check(New("Only folders").SequenceEqual(new[] { deep }) && New("Empty").Count == 0, "folder: one with only folders shows what is in those, an empty one is closed");
        bool told = false; FolderPeek.Forget(); FolderPeek.Get(Path.Combine(dir, "Mixed"), () => told = true);
        Check(Until(() => told) && FolderPeek.Get(Path.Combine(dir, "Mixed"), null).Count == 3, "folder: looked at in the background, and it says when it knows");
        // drawn at every size: inside its room, the files higher under the mouse, the empty one lower than a full one
        var wrong = new List<string>();
        foreach (int w in new[] { 16, 21, 34, 56, 84, 130, 200 })
        {
            int Top(IList<string> files, double lift)
            {
                using (var bmp = new Bitmap(w + 20, w + 20))
                {
                    using (var g = Graphics.FromImage(bmp)) FolderArt.Draw(g, new RectangleF(10, 10, w, w), files, lift, null);
                    int top = 999;
                    for (int y = 0; y < bmp.Height; y++) for (int x = 0; x < bmp.Width; x++) if (bmp.GetPixel(x, y).A > 60) { if (top == 999) top = y; if (x < 8 || x > w + 11 || y < 8 || y > w + 11) { wrong.Add(w + ": outside at " + x + "," + y); y = bmp.Height; break; } }
                    return top;
                }
            }
            int shut = Top(New("Empty"), 0), full = Top(New("Mixed"), 0), up = Top(New("Mixed"), 1);
            if (!(full <= shut && up <= full && (w < 30 || full < shut && up < full))) wrong.Add(w + ": tops " + shut + " " + full + " " + up);
        }
        Check(wrong.Count == 0, "folder: drawn whole at every size, its files slide up", string.Join("; ", wrong));
        using (var bmp = new Bitmap(100, 100)) using (var g = Graphics.FromImage(bmp)) for (int i = 0; i < 900; i++) FolderArt.Draw(g, new RectangleF(0, 0, 20 + i % 300, 90), null, 0, null);
        Check(FolderArt.KeptForTest <= 500, "folder: only so many pieces are kept", FolderArt.KeptForTest.ToString());
    }

    static void NewsDotTests()
    {
        bool was = Anim.Off;
        try
        {
            Anim.Off = false;
            using (var w = new WhatsNewWindow(WhatsNew.Newest(WhatsNew.All, "3.3.0"), 1f))
            {
                w.Show(); Pump(200);
                float d0 = w.DotForTest; w.StepForTest(1);
                Check(Math.Abs(w.DotForTest - d0) < .2f, "what's new dot: it leaves from where it was", w.DotForTest.ToString());
                float most = 0, last = d0; bool back = false; var sw = System.Diagnostics.Stopwatch.StartNew();
                while (w.DotMovesForTest && sw.ElapsedMilliseconds < 1500) { Pump(8); most = Math.Max(most, w.DotRectForTest.Width); back |= w.DotForTest < last - .001f; last = w.DotForTest; }
                Check(sw.ElapsedMilliseconds < 420 && Math.Abs(w.DotForTest - 1) < .001f && !back && w.DotRectForTest.Width < 8.1f, "what's new dot: about 200 ms, never backwards, round again at the end", sw.ElapsedMilliseconds + " ms, at " + w.DotForTest);
                Check(most > 9 && most < 24, "what's new dot: it stretches a little on the way", most.ToString());
                w.StepForTest(1); Pump(60); float mid = w.DotForTest; w.StepForTest(1);
                Check(Math.Abs(w.DotForTest - mid) < .35f, "what's new dot: a quick second click carries on from there", mid + " to " + w.DotForTest);
                w.StepForTest(-3); Until(() => !w.DotMovesForTest);
                Check(Math.Abs(w.DotForTest) < .001f && w.AtForTest == 0, "what's new dot: and all the way back");
                Check(Until(() => w.ClipPlayingForTest || !WhatsNew.All.Any(x => x.Clip.Length > 0), 4000), "what's new dot: the clip plays once it has arrived");
                Anim.Off = true; w.StepForTest(2);
                Check(!w.DotMovesForTest && Math.Abs(w.DotForTest - 2) < .001f, "what's new dot: animations off, it is simply there");
            }
        }
        finally { Anim.Off = was; }
    }
}
