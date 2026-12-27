using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 3.1.1: the tick on a lifted Gallery card, and the selection after opening a file. Made-up files only.
static partial class Test
{
    static void Fixes311Selection()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string dir = Path.Combine(root, "sel311"); Directory.CreateDirectory(dir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        Directory.CreateDirectory(st.TargetDir(Kind.Images));
        for (int i = 0; i < 4; i++) using (var b = new Bitmap(80, 60)) b.Save(Path.Combine(st.TargetDir(Kind.Images), "Picture " + i + ".png"));
        var mode = Theme.Mode; bool anim = Anim.Off;
        MainWindow w = null;
        try
        {
            Anim.Off = false;
            GlassUi.ResetForTest(); GlassUi.ForTest = true; GlassUi.Allow = true;
            st.ToGlass();
            bool glass = GlassUi.Start();
            Check(glass, "tick: glass starts", GlassUi.Why);
            w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
            w.Show(); w.SyncGlass(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(3); Pump(400);
            var v = w.GalleryForTest; w.GalleryFilterForTest("images"); w.SetGalleryView(RowView.Icons); Pump(600);
            var cell = v.CellRectForTest(1);
            var tick = v.TickForTest(cell); var bin = v.BinForTest(cell);
            Check(tick.Y + tick.Height / 2 == bin.Y + bin.Height / 2 && tick.X + tick.Width / 2 - cell.X == cell.Right - (bin.X + bin.Width / 2), "tick: level with the bin, as far from its side", tick + " " + bin);

            var host = GlassUi.Of(w);
            var mid = new Point(cell.X + cell.Width / 2, cell.Y + cell.Height / 2);
            host.MouseForTest = () => w.PointToClient(v.PointToScreen(mid));
            v.MoveForTest(mid); Pump(900);
            // where the top and left of the tick are DRAWN on the lifted card, just inside its rim
            foreach (var at in new[] { new Point(tick.X + tick.Width / 2, tick.Y + 2), new Point(tick.X + tick.Width / 2, tick.Bottom - 2), new Point(tick.X + 2, tick.Y + tick.Height / 2) })
            {
                v.ClearPicked(); w.GalleryRouteForTest = null;
                var p = v.LiftedForTest(1, at);
                v.MoveForTest(p); v.PressForTest(p, p); Pump(30);
                Check(w.GalleryRouteForTest == null && v.Picked.Count == 1 && v.Picked[0].Path == v.Shown[1].Path, "tick: a click on the drawn tick picks, it never opens", at + " drawn at " + p + ", route " + w.GalleryRouteForTest + ", picked " + v.Picked.Count);
            }
            Check(v.LiftedForTest(1, tick.Location).Y < tick.Y, "tick: the card really was lifted", v.LiftedForTest(1, tick.Location) + " " + tick.Location);

            // open from the keys, with something picked
            v.ClearPicked(); v.Pick(v.Shown[2].Path); v.KeyForTest(System.Windows.Forms.Keys.Enter); Pump(30);
            Check(v.Picked.Count == 0, "selection: opening with Enter lets go", v.Picked.Count.ToString());

            v.ClearPicked(); v.Pick(v.Shown[2].Path);
            using (var m = Menus.Make(1f))
            {
                w.IconsForTest(m, v.Shown[2].Path).Act(FileMenu.OpenName).Run();
                Check(v.Picked.Count == 0, "selection: opening from the menu lets go", v.Picked.Count.ToString());
            }
        }
        finally { try { w?.Close(); w?.Dispose(); } catch { } GlassUi.ResetForTest(); Theme.SetMode(mode); Anim.Off = anim; }

        using (var l = new RowList(1f) { Size = new Size(500, 300) })
        {
            string opened = null;
            var rows = Enumerable.Range(0, 3).Select(i => new RowItem { Title = "file " + i, Key = "k" + i }).ToList();
            l.Act += (r, a) => { if (a == "open") opened = r.Title; };
            l.SetRows(rows);
            l.Select(rows[1]); l.KeyForTest(System.Windows.Forms.Keys.Enter);
            Check(opened == "file 1" && l.Selected.Count == 0, "selection: Enter on a list opens and lets go", opened + " " + l.Selected.Count);
            opened = null; l.Select(rows[2]); l.DoubleClickForTest(rows[2]);
            Check(opened == "file 2" && l.Selected.Count == 0, "selection: a double-click opens and lets go, its release too", opened + " " + l.Selected.Count);
        }
    }
}
