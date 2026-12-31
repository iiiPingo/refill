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
