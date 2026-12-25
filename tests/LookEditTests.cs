using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// the picture editor in quick look: made-up pictures only
static partial class Test
{
    // a JPG that says "turn me" the way a phone does (EXIF orientation), with a made-up place in it
    static string PhoneJpg(string path, Bitmap b, int turn)
    {
        byte[] jpg; using (var m = new MemoryStream()) { b.Save(m, ImageFormat.Jpeg); jpg = m.ToArray(); }
        var note = new byte[] { 0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)turn, 0, 0, 0, 0, 0, 0, 0 };
        File.WriteAllBytes(path, jpg.Take(2).Concat(note).Concat(jpg.Skip(2)).ToArray());
        return path;
    }

    static void LookEditTests()
    {
        string d = Path.Combine(root, "edit"); Directory.CreateDirectory(d);

        // ---- photos taken with the phone on its side stand upright (they lay sideways in quick look and the Gallery)
        using (var b = new Bitmap(400, 200))
        {
            using (var g = Graphics.FromImage(b)) { g.Clear(Color.Blue); g.FillRectangle(Brushes.Red, 0, 0, 200, 200); }   // red on the left
            var wrong = new List<string>();
            foreach (var (turn, w, h, x, y) in new[] { (1, 400, 200, 50, 100), (3, 400, 200, 350, 100), (6, 200, 400, 100, 50), (8, 200, 400, 100, 350) })
            {
                string p = PhoneJpg(Path.Combine(d, "phone" + turn + ".jpg"), b, turn);
                using (var t = ImageProbe.Fit(p, 400, 400, out var full))
                    if (t == null || t.Width != w || t.Height != h || full != new Size(w, h) || !LookNear(t.GetPixel(x, y), Color.Red)) wrong.Add(turn + ": " + t?.Size + " " + full);
                using (var pic = EditPic.From(p)) if (pic.Size != new Size(w, h)) wrong.Add("editor " + turn + ": " + pic.Size);
            }
            Check(wrong.Count == 0, "photos: turned the way the phone says, in lists, quick look and the editor", string.Join("; ", wrong));
        }

        // ---- the finished picture: a turned picture lands where the editor's own maths puts it, at full size
        using (var b = new Bitmap(1000, 600)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.Gray); b.Save(Path.Combine(d, "base.png")); }
        using (var b = new Bitmap(200, 100)) { using (var g = Graphics.FromImage(b)) { g.Clear(Color.Red); g.FillRectangle(Brushes.Lime, 100, 0, 100, 100); } b.Save(Path.Combine(d, "small.png")); }
        using (var st = new LookEditState(Path.Combine(d, "base.png"), 0, false))
        {
            st.Start(EditPic.From(st.Path)); var add = EditPic.From(Path.Combine(d, "small.png")); st.Keep(add);
            st.Mark(); st.Doc.Things.Add(new EditThing { Id = st.NewId(), Kind = EditKind.Picture, X = 400, Y = 300, W = 300, H = 150, A = 30, Pic = add });
            string Lands(string what)
            {
                var t = st.Doc.Things[0];
                using (var full = LookEditArt.Full(st.Doc, st.Base))
                {
                    if (full.Size != st.Doc.Out) return what + ": " + full.Size;
                    foreach (int sx in new[] { -1, 1 }) foreach (int sy in new[] { -1, 1 })
                    {
                        PointF At(float off) { var p = t.Out(new PointF(sx * (t.W / 2 + off), sy * (t.H / 2 + off))); return new PointF(p.X - st.Doc.Crop.X, p.Y - st.Doc.Crop.Y); }
                        PointF i = At(-4), o = At(4);
                        var want = sx < 0 != t.Flip ? Color.Red : Color.Lime;
                        if (!LookNear(full.GetPixel((int)i.X, (int)i.Y), want)) return what + ": inside corner " + sx + "," + sy + " is " + full.GetPixel((int)i.X, (int)i.Y);
                        if (!LookNear(full.GetPixel((int)o.X, (int)o.Y), Color.Gray)) return what + ": outside corner " + sx + "," + sy + " is " + full.GetPixel((int)o.X, (int)o.Y);
                    }
                    return null;
                }
            }
            var bad = new List<string> { Lands("added") };
            st.Mark(); st.Doc.Rotate(); bad.Add(Lands("rotated"));
            st.Mark(); st.Doc.Flip(); bad.Add(Lands("flipped"));
            st.Mark(); st.Doc.Crop = new RectangleF(50, 100, 500, 800); bad.Add(Lands("cropped"));
            Check(bad.All(x => x == null), "editor: an added, turned picture is saved exactly where it is shown, also after Rotate, Flip and Crop", string.Join("; ", bad.Where(x => x != null)));

            var last = st.Doc; int steps = 0; while (st.Undo()) steps++;
            bool empty = st.Doc.Things.Count == 0 && st.Doc.W == 1000 && st.Doc.Turn == 0 && !st.Doc.Mirror && !st.Dirty;
            while (st.Redo()) steps++;
            Check(steps == 8 && empty && ReferenceEquals(st.Doc, last), "editor: Undo goes back to the untouched picture and Redo gives every step back", steps + " " + empty);
        }

        // ---- blur: what was under it can't be told any more
        using (var b = new Bitmap(600, 300)) { using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); for (int x = 0; x < 600; x += 12) g.FillRectangle(Brushes.Black, x, 0, 6, 300); } b.Save(Path.Combine(d, "lines.png")); }
        using (var st = new LookEditState(Path.Combine(d, "lines.png"), 0, false))
        {
            st.Start(EditPic.From(st.Path)); st.Mark();
            st.Doc.Things.Add(new EditThing { Id = st.NewId(), Kind = EditKind.Blur, X = 300, Y = 150, W = 300, H = 150, Seed = 7 });
            using (var full = LookEditArt.Full(st.Doc, st.Base))
            {
                var row = Enumerable.Range(200, 200).Select(x => (int)full.GetPixel(x, 150).R).ToList();
                Check(row.Max() - row.Min() < 60 && full.GetPixel(2, 5).R < 30 && full.GetPixel(8, 5).R > 220, "editor: blur leaves no line to read, and only where it lies", row.Min() + " to " + row.Max());
            }
        }

        // ---- Save copy, in the window
        var set = new Settings { FilesRoot = Path.Combine(d, "Files"), WatchDownloads = false };
        var win = new MainWindow(set, new History(Path.Combine(d, "h.log")), new Snapshot(Path.Combine(d, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            win.Show(); win.ClientSize = new Size(1100, 720); win.ShowPageForTest(3); Application.DoEvents();
            string photo; using (var b = new Bitmap(400, 200)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.Teal); photo = PhoneJpg(Path.Combine(d, "Trip.jpg"), b, 6); }
            byte[] was = File.ReadAllBytes(photo);
            var ask = new QuickLookRequest(); ask.Files.Add(photo); win.OpenLookForTest(ask); Application.DoEvents();
            win.LookViewForTest.StartEdit();
            Check(Till(() => win.LookViewForTest.EditForTest?.State.Doc != null), "editor: opens on a photo");
            var ed = win.LookViewForTest.EditForTest; ed.Press("flip");
            Check(ed.State.Dirty, "editor: Flip is a change");
            ed.SaveCopy(null); Till(() => !ed.State.Busy); ed.SaveCopy(null); Till(() => !ed.State.Busy);
            string one = Path.Combine(d, "Trip (edited).jpg"), two = Path.Combine(d, "Trip (edited) (2).jpg");
            Check(File.Exists(one) && File.Exists(two) && File.ReadAllBytes(photo).SequenceEqual(was) && !ed.State.Dirty, "editor: Save copy writes a new file each time and leaves the photo as it was", string.Join(", ", Directory.GetFiles(d, "Trip*").Select(Path.GetFileName)));
            if (File.Exists(one)) using (var i = Image.FromFile(one)) Check(i.Size == new Size(200, 400) && !i.PropertyIdList.Contains(0x0112) && !i.PropertyIdList.Contains(0x8825), "editor: the copy stands upright and carries no place or turning notes", i.Size + " " + string.Join(",", i.PropertyIdList));
            int asked = 0; LookEdit.AnswerForTest = () => { asked++; return DialogResult.Cancel; };
            ed.Press("flip"); ed.StepOut(); ed.StepOut();
            Check(asked > 0 && win.LookViewForTest.Editing, "editor: leaving with changes asks first, and Keep editing stays", asked + " " + win.LookViewForTest.Editing);
        }
        finally { LookEdit.AnswerForTest = null; try { win.Close(); win.Dispose(); } catch { } }
    }
}
