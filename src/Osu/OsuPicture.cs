using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Refill
{
    // The replay's picture: the map's background (or the last preview) with rounded corners and a play mark. A click plays
    // the video when there is one, else makes a preview.
    sealed class OsuPicture : MbControl, IPictured, ILit
    {
        RectangleF ILit.LitPart(out float rad) { rad = S(12); return Frame; }
        Image img;
        public string Empty = "";
        public string File_ = "";   // what is showing
        public OsuPicture(float scale) : base(scale)
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Size = new Size(S(480), S(270));
            AccessibleName = "Picture of the replay's map. Press to play.";
        }

        // where the picture itself is: 16 by 9, from the left edge
        public Rectangle Frame
        {
            get
            {
                int w = Math.Min(Width, Height * 16 / 9);
                return new Rectangle(0, 0, Math.Max(1, w), Math.Max(1, Math.Min(Height, w * 9 / 16)));
            }
        }

        public void Show(string file)
        {
            Image next = null;
            try
            {
                if (file != null && File.Exists(file))
                    using (var ms = new MemoryStream(File.ReadAllBytes(file)))
                    using (var from = Image.FromStream(ms)) next = new Bitmap(from);
            }
            catch (Exception ex) { Log.Hidden(ex); }
            var was = img;
            img = next;
            File_ = next != null ? file : "";
            was?.Dispose();
            Invalidate();
        }
        public bool HasPicture => img != null;

        protected override bool IsInputKey(Keys k) => k == Keys.Enter || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var f = Frame;
            float rad = S(12);
            if (img != null)
            {
                // cover the frame, cut to the rounded shape (a texture brush keeps the corners smooth)
                float k = Math.Max(f.Width / (float)img.Width, f.Height / (float)img.Height);
                using (var brush = new TextureBrush(img, WrapMode.Clamp))
                {
                    brush.TranslateTransform(f.X + (f.Width - img.Width * k) / 2, f.Y + (f.Height - img.Height * k) / 2);
                    brush.ScaleTransform(k, k);
                    using (var path = Round(f, rad)) g.FillPath(brush, path);
                }
            }
            else Theme.Fill(g, f, Theme.Inner, rad);
            Theme.Stroke(g, f, Ring ? Theme.Sub : Theme.Border, rad, Math.Max(1, s));
            int d = S(56), cx = f.X + f.Width / 2, cy = f.Y + f.Height / 2;
            using (var b = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
            using (var b = new SolidBrush(Color.White))
                g.FillPolygon(b, new[] { new PointF(cx - d * .13f, cy - d * .2f), new PointF(cx - d * .13f, cy + d * .2f), new PointF(cx + d * .22f, cy) });
            if (img == null && Empty.Length > 0)
                using (var font = Theme.Body(9f))
                    Ux.Text(g, Empty, font, new Rectangle(f.X + S(12), cy + d / 2 + S(6), f.Width - S(24), S(24)), Theme.Sub, Ux.C);
        }

        static GraphicsPath Round(Rectangle r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void Dispose(bool disposing) { if (disposing) { img?.Dispose(); img = null; } base.Dispose(disposing); }
    }
}
