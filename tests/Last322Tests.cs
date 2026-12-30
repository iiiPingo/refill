using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 3.2.2, the last few: upscaling by hand in a folder that is only shown, Remove from Gallery on the empty space, and three more rows on Everyday
static partial class Test
{
    static void Last322()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string was = Paths.DataDir, dir = Path.Combine(root, "last322"), share = Path.Combine(dir, "Share"), inner = Path.Combine(share, "Holiday"), kept = Path.Combine(dir, "Kept");
        foreach (var d in new[] { inner, kept, Path.Combine(dir, "data") }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(share, "notes.txt"), "made up"); File.WriteAllText(Path.Combine(inner, "more.txt"), "made up");
        var before = TreeSnapshot(share);
        Paths.DataDir = Path.Combine(dir, "data");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var lf = new LinkedFolder { Id = "cccc3333", Name = "Share", Path = share };
        st.Linked.Add(lf); st.NeverTouch.Add(kept);
        List<string> Rows(ToolStrip m) { using (m) return m.Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToList(); }
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Text = "TEST" };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(3); Pump(200);

            Check(w.UpscaleRefusal(share) == null && w.UpscaleRefusal(inner) == null, "upscale: works in a linked folder Refill doesn't organise", w.UpscaleRefusal(share) ?? "");
            Check(w.UpscaleRefusal(kept) != null, "upscale: a never-touch folder is still refused");

            Check(!Rows(w.GalleryMenuForTest(null)).Any(x => x.StartsWith("Remove")), "gallery space: nothing to remove on All");
            w.GalleryFilterForTest(lf.ChipKey); Pump(200);
            Check(Rows(w.GalleryMenuForTest(null)).Last() == "Remove from Gallery", "gallery space: a linked pill can be removed there", string.Join(",", Rows(w.GalleryMenuForTest(null))));
            using (var m = w.GalleryMenuForTest(null)) m.Items.OfType<ToolStripMenuItem>().Last().PerformClick();
            Pump(200);
            Check(st.Linked.Count == 0 && w.GalleryShowsForTest == "all" && TreeSnapshot(share) == before, "gallery space: it goes, back to All, and its files stay");

            foreach (var label in new[] { "Speed limit", "osu! mode", "Under the mouse" })
                Check(w.SettingEntriesForTest.Count(x => x.Label == label) == 1 && w.SettingEntriesForTest.Any(x => x.Label == label && x.Section == "everyday"), "everyday: " + label + " is there, once");
            w.ShowPageForTest(12); Pump(300);
            Check(w.EverydaySpeedForTest.Text == Fmt.Speed(0), "everyday: no speed limit to start with", w.EverydaySpeedForTest.Text);
            w.SetSpeedForTest(5120); Pump(100);
            Check(w.EverydaySpeedForTest.Text == Fmt.Speed(5120) && Settings.Load().DlLimitKB == 5120, "everyday: a speed limit shows at once and is kept", w.EverydaySpeedForTest.Text);
            Segmented PickOf(string label)
            {
                var text = w.SettingEntriesForTest.Single(x => x.Label == label).Row; var at = text.RectangleToScreen(text.ClientRectangle);
                IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));
                return All(w.PageForTest(12)).OfType<Segmented>().OrderBy(g => Math.Abs(g.PointToScreen(new Point(0, g.Height / 2)).Y - (at.Top + at.Height / 2))).First();
            }
            void Right(Control c) => typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(c, new object[] { new KeyEventArgs(System.Windows.Forms.Keys.Right) });
            Right(PickOf("Under the mouse")); Pump(100);
            Check(st.GlassLight == "accent" && GlassUi.AccentLight && Settings.Load().GlassLight == "accent", "everyday: Accent light works from there", st.GlassLight);
            Right(PickOf("osu! mode")); Pump(100);
            Check(OsuSettings.Load().Mode == "on", "everyday: osu! mode works from there", OsuSettings.Load().Mode);
        }
        finally { w.Close(); w.Dispose(); Paths.DataDir = was; st.GlassLight = "soft"; st.ToGlass(); }
    }
}
