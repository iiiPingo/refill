using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// hold the button on a picture to see it as it was: in the editor, and on an upscale's Compare
static partial class Test
{
    static void Raise(Control c, string what, MouseEventArgs e) =>
        typeof(Control).GetMethod(what, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(c, new object[] { e });

    static void HoldOriginalTests()
    {
        string d = Path.Combine(root, "hold"); Directory.CreateDirectory(d);
        string photo = Path.Combine(d, "a.png"), made = Path.Combine(d, "a (upscaled).png");
        using (var b = new Bitmap(400, 200))
        {
            using (var g = Graphics.FromImage(b)) { g.Clear(Color.Blue); g.FillRectangle(Brushes.Red, 0, 0, 200, 200); }
            b.Save(photo, ImageFormat.Png);
        }
        using (var b = new Bitmap(800, 400)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.Lime); b.Save(made, ImageFormat.Png); }

        var set = new Settings { FilesRoot = Path.Combine(d, "Files"), WatchDownloads = false };
        using (var win = new MainWindow(set, new History(Path.Combine(d, "h.log")), new Snapshot(Path.Combine(d, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false })
        {
            win.Show(); win.ClientSize = new Size(1100, 720); win.ShowPageForTest(3); Pump(100);
            var ask = new QuickLookRequest(); ask.Files.Add(photo); win.OpenLookForTest(ask); Pump(100);
            win.LookViewForTest.StartEdit();
            Check(Till(() => win.LookViewForTest.EditForTest?.State.Doc != null), "hold: the editor opens");
            var ed = win.LookViewForTest.EditForTest; Pump(300);
            MouseEventArgs At(int dx = 0) { var r = ed.PlacedForTest; return new MouseEventArgs(MouseButtons.Left, 1, (int)(r.X + r.Width / 4) + dx, (int)(r.Y + r.Height / 2), 0); }
            Color Shown() { var v = ed.ViewForTest(); var a = At(); var canvasAt = ed.PlacedForTest; return v.GetPixel((int)(canvasAt.X + canvasAt.Width / 4) - (int)ed.CanvasForTest.X, (int)(canvasAt.Y + canvasAt.Height / 2) - (int)ed.CanvasForTest.Y); }

            Raise(ed, "OnMouseDown", At()); Pump(300);
            Check(!ed.PeekingForTest, "hold: an untouched picture has nothing else to show");
            Raise(ed, "OnMouseUp", At());

            ed.Press("flip"); Pump(200);
            Check(LookNear(Shown(), Color.Blue), "hold: flipped, the left half is blue", Shown().ToString());
            Raise(ed, "OnMouseDown", At()); Pump(40);
            Check(!ed.PeekingForTest, "hold: a quick click shows nothing");
            Pump(300);
            Check(ed.PeekingForTest && LookNear(Shown(), Color.Red), "hold: held, the picture as it was, in the same place", ed.PeekingForTest + " " + Shown());
            Raise(ed, "OnMouseUp", At()); Pump(100);
            Check(!ed.PeekingForTest && LookNear(Shown(), Color.Blue), "hold: let go, the edit is back");
            Check(ed.State.CanUndo && ed.State.Dirty, "hold: nothing about the edit changed");
            ed.State.Undo(); Check(!ed.State.CanUndo, "hold: and it made no Undo step of its own"); ed.State.Redo(); ed.Press("flip"); ed.Press("flip"); Pump(100);

            ed.Press("pen"); Pump(100);
            Raise(ed, "OnMouseDown", At()); Pump(300);
            Check(!ed.PeekingForTest, "hold: not while a tool is in use");
            Raise(ed, "OnMouseUp", At()); ed.Press("pen");
        }

        // an upscale's Compare: the new picture, and the old one while held
        using (var host = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = new Size(1200, 800) })
        {
            host.Show();
            var req = new QuickLookRequest { MadeFrom = photo }; req.Files.Add(made);
            var q = new QuickLookView(req, new ConvertOptions(), 1f, (v, a, p) => { }) { Bounds = host.ClientRectangle };
            host.Controls.Add(q); q.Open();
            LookPicture Pic() => q.ViewsForTest.OfType<LookPicture>().FirstOrDefault();
            Check(Till(() => Pic()?.HasPicture == true) && q.ViewsForTest.Count == 1, "hold: an upscale's Compare is one picture");
            var pic = Pic(); Pump(300);
            Color Middle() { using (var b = new Bitmap(pic.Width, pic.Height)) { pic.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); return b.GetPixel(b.Width / 2 - 50, b.Height / 2); } }
            var on = new MouseEventArgs(MouseButtons.Left, 1, pic.Left + pic.Width / 2, pic.Top + pic.Height / 2, 0);
            Raise(q, "OnMouseDown", on);
            Check(Till(() => pic.PeekingForTest) && LookNear(Middle(), Color.Red), "hold: held, the picture it was made from", Middle().ToString());
            Raise(q, "OnMouseUp", on);
            Check(!pic.PeekingForTest && LookNear(Middle(), Color.Lime), "hold: let go, the new one", Middle().ToString());
        }
    }
}
