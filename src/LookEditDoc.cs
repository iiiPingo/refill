using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace Refill
{
    enum EditKind { Picture, Text, Pen, Arrow, Box, Blur }

    // a picture the editor works with: a screen-sized copy in memory, and where the full one is read from when it is saved
    sealed class EditPic : IDisposable
    {
        public const long MostPixels = 100L * 1000 * 1000;
        public const int ScreenSide = 2560;
        public const string TooBig = "That picture is over 100 megapixels, too big to edit here.";

        public string Path;        // null: it only came from the clipboard or a browser, and Whole is all there is
        public int Frame;          // of a GIF
        Bitmap whole;
        public Bitmap Small;
        public Size Size;

        // off the window's thread
        public static EditPic From(string path, int frame = 0)
        {
            if (!File.Exists(path)) throw new IOException("It isn't there any more.");
            ImageProbe.Fit(path, 1, 1, out var probe);
            if ((long)probe.Width * probe.Height > MostPixels) throw new IOException(TooBig);
            var p = new EditPic { Path = path, Frame = frame };
            using (var full = p.Open()) p.Fill(full);
            return p;
        }

        public static EditPic From(Bitmap picture)
        {
            if ((long)picture.Width * picture.Height > MostPixels) { picture.Dispose(); throw new IOException(TooBig); }
            var p = new EditPic { whole = picture };
            p.Fill(picture);
            return p;
        }

        void Fill(Bitmap full)
        {
            if ((long)full.Width * full.Height > MostPixels) throw new IOException(TooBig);
            Size = full.Size;
            var fit = ImageIo.Fit(full, ScreenSide);
            Small = Plain(fit);
            if (fit != full) fit.Dispose();
        }

        // the full picture, upright; the caller disposes it
        public Bitmap Open()
        {
            if (whole != null) lock (whole) return Plain(whole);
            if (Frame > 0 || Formats.Ext(Path) == "gif")
                using (var ms = new MemoryStream(File.ReadAllBytes(Path)))
                using (var img = Image.FromStream(ms))
                {
                    if (Frame > 0) img.SelectActiveFrame(FrameDimension.Time, Math.Min(Frame, img.GetFrameCount(FrameDimension.Time) - 1));
                    return Plain(img);
                }
            using (var b = ImageIo.Load(Path)) return Plain(b);
        }

        // the same pixels in the one format everything here is drawn in, at 96 dpi
        public static Bitmap Plain(Image i)
        {
            var b = new Bitmap(i.Width, i.Height, PixelFormat.Format32bppPArgb);
            b.SetResolution(96, 96);
            using (var g = Graphics.FromImage(b))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(i, new Rectangle(0, 0, b.Width, b.Height), 0, 0, i.Width, i.Height, GraphicsUnit.Pixel);
            }
            return b;
        }

        public void Dispose() { Small?.Dispose(); Small = null; if (whole != null) lock (whole) whole.Dispose(); whole = null; }
    }

    // one thing on the picture. X and Y are its middle and everything is in the picture's own pixels, so the screen and the
    // saved copy are the same drawing at two sizes
    sealed class EditThing
    {
        public int Id;
        public EditKind Kind;
        public float X, Y, W, H, A;          // A: degrees, clockwise
        public float Opacity = 1, Round;     // Round: 0 square to 1 fully round
        public Color Ink = Color.White;
        public float Thick = 4;              // a line's width; for words, how tall the letters are
        public string Text = "";
        public bool Wrapped;                 // words: W was set by hand, so lines break at it
        public EditPic Pic;
        public RectangleF Cut = new RectangleF(0, 0, 1, 1);   // the part of the picture that shows, 0 to 1, as it is drawn (after Flip)
        public bool Flip;
        public PointF[] Pts;                 // a pen line, each point -.5 to .5 of the box; never changed in place
        public int Seed;

        public EditThing Copy() => (EditThing)MemberwiseClone();
        public bool Inked => Kind == EditKind.Pen || Kind == EditKind.Arrow || Kind == EditKind.Box || Kind == EditKind.Text;
        public bool Roundable => Kind == EditKind.Picture || Kind == EditKind.Box || Kind == EditKind.Blur;
        public float Corner => Round * Math.Min(W, H) / 2;

        // between the picture's pixels and the thing's own, measured from its middle
        public PointF In(PointF p) => Turn(new PointF(p.X - X, p.Y - Y), -A);
        public PointF Out(PointF p) { var q = Turn(p, A); return new PointF(q.X + X, q.Y + Y); }
        public static PointF Turn(PointF p, float degrees)
        {
            double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            return new PointF((float)(p.X * c - p.Y * s), (float)(p.X * s + p.Y * c));
        }

        // the upright box round it
        public RectangleF Around()
        {
            double a = A * Math.PI / 180, c = Math.Abs(Math.Cos(a)), s = Math.Abs(Math.Sin(a));
            float w = (float)(W * c + H * s), h = (float)(W * s + H * c);
            return new RectangleF(X - w / 2, Y - h / 2, w, h);
        }

        // upright things lie on whole pixels, so an added picture stays sharp
        public void Settle()
        {
            if (A % 90 != 0 || Kind == EditKind.Pen || Kind == EditKind.Arrow) return;
            var r = Around();
            X += (float)Math.Round(r.X) - r.X; Y += (float)Math.Round(r.Y) - r.Y;
        }

        public static float Norm(float a) { a %= 360; return a > 180 ? a - 360 : a <= -180 ? a + 360 : a; }
    }

    // the base picture (turned, mirrored, cropped) and what lies on it, bottom first
    sealed class EditDoc
    {
        public int W, H;               // the whole base picture as it stands now
        public int Turn; public bool Mirror;   // quarter turns clockwise, then mirrored
        public RectangleF Crop;
        public List<EditThing> Things = new List<EditThing>();
        public EditPic Pic; public EditUp Up;   // the base picture, and what it was before it was made bigger
        public int Rev;                // the same number means the same picture

        public EditDoc Copy() => new EditDoc { W = W, H = H, Turn = Turn, Mirror = Mirror, Crop = Crop, Rev = Rev, Pic = Pic, Up = Up, Things = Things.Select(t => t.Copy()).ToList() };
        public Size Out => new Size(Math.Max(1, (int)Math.Round(Crop.Width)), Math.Max(1, (int)Math.Round(Crop.Height)));
        public EditThing Find(int id) => Things.FirstOrDefault(t => t.Id == id);

        // everything goes round together, a quarter to the right
        public void Rotate()
        {
            Turn = (Turn + (Mirror ? 3 : 1)) % 4;
            float h = H;
            Crop = new RectangleF(h - Crop.Bottom, Crop.X, Crop.Height, Crop.Width);
            foreach (var t in Things) { float x = t.X; t.X = h - t.Y; t.Y = x; t.A = EditThing.Norm(t.A + 90); }
            int was = W; W = H; H = was;
        }

        // left and right change places. Words move but still read
        public void Flip()
        {
            Mirror = !Mirror;
            Crop.X = W - Crop.Right;
            foreach (var t in Things)
            {
                t.X = W - t.X;
                t.A = EditThing.Norm(t.Kind == EditKind.Arrow ? 180 - t.A : -t.A);
                if (t.Kind == EditKind.Picture) { t.Flip = !t.Flip; t.Cut.X = 1 - t.Cut.Right; }
                if (t.Kind == EditKind.Pen) t.Pts = t.Pts.Select(p => new PointF(-p.X, p.Y)).ToArray();
            }
        }

        public RotateFlipType Base => Mirror
            ? new[] { RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate90FlipX, RotateFlipType.Rotate180FlipX, RotateFlipType.Rotate270FlipX }[Turn]
            : new[] { RotateFlipType.RotateNoneFlipNone, RotateFlipType.Rotate90FlipNone, RotateFlipType.Rotate180FlipNone, RotateFlipType.Rotate270FlipNone }[Turn];
    }

    // an edit in progress. It belongs to quick look's request, so a new text size, theme or window size doesn't lose it
    sealed class LookEditState : IDisposable
    {
        public readonly string Path;
        public readonly int Frame; public readonly bool Moving;   // a GIF: the frame that was on screen
        public EditPic Base => Doc.Pic;
        public EditPic First => pics.Count > 0 ? pics[0] : null;   // the picture as it was opened: what holding the mouse shows
        public EditUpWork Work;             // the picture is being made bigger, or that failed
        public EditDoc Doc;
        public string Tool;                 // "pen", "arrow", "box", "text", "blur" or none
        public int Picked = -1;             // the thing that is selected
        public bool Busy;                   // a copy is being made
        public string Said;
        public LookEdit View;               // the one on screen just now
        readonly List<EditDoc> undo = new List<EditDoc>(), redo = new List<EditDoc>();
        readonly List<EditPic> pics = new List<EditPic>();
        int rev, saved, ids;
        public bool Gone { get; private set; }

        public LookEditState(string path, int frame, bool moving) { Path = path; Frame = frame; Moving = moving; }

        public bool Dirty => Doc != null && Doc.Rev != saved;
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;
        public EditThing One => Doc?.Find(Picked);

        public void Start(EditPic b)
        {
            pics.Add(b);
            Doc = new EditDoc { Pic = b, W = b.Size.Width, H = b.Size.Height, Crop = new RectangleF(0, 0, b.Size.Width, b.Size.Height) };
        }

        public void Keep(EditPic p) { if (Gone) p.Dispose(); else pics.Add(p); }
        public int NewId() => ++ids;
        public void Saved(int revision) => saved = revision;

        // call before a change: this is what Undo comes back to
        public void Mark()
        {
            undo.Add(Doc.Copy());
            if (undo.Count > 200) undo.RemoveAt(0);
            redo.Clear();
            Doc.Rev = ++rev;
        }
        // one more change in the same step
        public void Touch() => Doc.Rev = ++rev;
        // the change came to nothing
        public void Unmark()
        {
            if (undo.Count == 0) return;
            Doc = undo[undo.Count - 1]; undo.RemoveAt(undo.Count - 1);
        }
        public bool Undo() => Swap(undo, redo);
        public bool Redo() => Swap(redo, undo);
        bool Swap(List<EditDoc> from, List<EditDoc> to)
        {
            if (from.Count == 0) return false;
            to.Add(Doc);
            Doc = from[from.Count - 1]; from.RemoveAt(from.Count - 1);
            if (One == null) Picked = -1;
            return true;
        }

        public void Dispose()
        {
            if (Gone) return;
            Gone = true;
            Work?.Stop.Cancel(); Work = null;
            foreach (var p in pics) p.Dispose();
            pics.Clear(); undo.Clear(); redo.Clear();
        }
    }
}
