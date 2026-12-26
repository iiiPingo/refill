using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // The text read from a picture: copy it or save it. Arabic reads right to left.
    sealed class OcrTextDialog : DarkDialog
    {
        protected override bool Plain => true;
        readonly TextBox box;
        public OcrTextDialog(string text, string source, float scale) : base("Text from the picture", scale, 440)
        {
            ClientSize = new Size(S(560), S(440));
            text = text ?? "";
            bool rtl = Bidi.IsRtl(text);
            box = new TextBox
            {
                Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true, BorderStyle = BorderStyle.None, WordWrap = true,
                BackColor = Theme.Field, ForeColor = Theme.Text, Font = rtl ? new Font("Segoe UI", 10.5f) : Theme.Body(10f),
                Location = new Point(S(24), S(60)), Size = new Size(S(512), S(300)),
                Text = text.Length == 0 ? "No text was found in this picture." : text,
                RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No,
            };
            Ux.Dark(box);   // Windows' own bar is white
            Controls.Add(box);
            var copy = new FlatBtn("Copy", s, true) { Location = new Point(S(560 - 24 - 120), S(380)), Width = S(120) };
            copy.Click += (o, e) => { try { if (text.Length > 0) Clipboard.SetText(text); copy.Text = "Copied"; } catch (Exception ex) { Log.Crash(ex); } };
            var save = new FlatBtn("Save as text…", s) { Location = new Point(S(560 - 24 - 120 - 10 - 150), S(380)), Width = S(150) };
            save.Click += (o, e) => SaveText(text, source);
            var close = new FlatBtn("Close", s) { Location = new Point(S(24), S(380)), Width = S(100) };
            close.Click += (o, e) => Close();
            Controls.AddRange(new Control[] { copy, save, close });
        }

        void SaveText(string text, string source)
        {
            string dir = source != null && !Path.GetFileName(source).StartsWith("Refill-clip-") ? Path.GetDirectoryName(source) : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string name = source != null && !Path.GetFileName(source).StartsWith("Refill-clip-") ? Path.GetFileNameWithoutExtension(source) + " (text).txt" : "Text from a picture.txt";
            using (var d = new SaveFileDialog { Title = "Save the text", Filter = "Text|*.txt", InitialDirectory = dir, FileName = name })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, text, new UTF8Encoding(true)); }   // a BOM so Notepad shows Arabic right
                catch (Exception ex) { DarkDialog.Tell(this, "Couldn't save it", ex.Message, s); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && box != null && box.Font != null && !ReferenceEquals(box.Font, Font)) box.Font.Dispose();
            base.Dispose(disposing);
        }
    }

    // A password for a PDF. When adding one, it's typed twice.
    sealed class PasswordDialog : DarkDialog
    {
        readonly DarkBox a, b;
        public string Password => a.Box.Text;
        public PasswordDialog(string title, string text, float scale, bool twice = false) : base(title, scale, twice ? 270 : 220)
        {
            Controls.Add(new SLabel { Text = text, Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(56)), Size = new Size(S(412), S(44)), BackColor = Theme.Bg, UseMnemonic = false });
            a = new DarkBox(s) { Location = new Point(S(24), S(108)), Size = new Size(S(412), S(36)) };
            a.Box.UseSystemPasswordChar = true;
            Controls.Add(a);
            int y = 166;
            if (twice)
            {
                b = new DarkBox(s) { Location = new Point(S(24), S(152)), Size = new Size(S(412), S(36)) };
                b.Box.UseSystemPasswordChar = true;
                Controls.Add(b);
                y = 214;
            }
            var ok = new FlatBtn("OK", s, true) { Location = new Point(S(460 - 24 - 130), S(y)), Width = S(130) };
            void Accept()
            {
                if (a.Box.Text.Length == 0) return;
                if (b != null && b.Box.Text != a.Box.Text) { DarkDialog.Tell(this, "They don't match", "Type the same password in both boxes.", s); return; }
                DialogResult = DialogResult.OK; Close();
            }
            ok.Click += (o, e) => Accept();
            EnterIn(a, Accept); if (b != null) EnterIn(b, Accept);
            var cancel = new FlatBtn("Cancel", s) { Location = new Point(S(460 - 24 - 130 - 10 - 110), S(y)), Width = S(110) };
            cancel.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(ok); Controls.Add(cancel);
            Shown += (o, e) => a.Box.Focus();
        }
    }

    // Scan: one photo per page. Drag the four corners onto the paper's edges (they start where Refill found them),
    // put the pages in order, pick colour, grey or black and white, and Refill makes one straight, clean PDF.
    sealed class ScanDialog : DarkDialog
    {
        readonly List<ScanPage> pages;
        readonly ScanPreview view;
        readonly SLabel count;
        readonly Segmented mode;
        readonly Toggle ocr;
        int at;
        public List<ScanPage> Pages => pages;
        public ScanMode Mode => (ScanMode)mode.Index;
        public bool Ocr => ocr.On;

        public ScanDialog(IEnumerable<string> files, ConvertOptions opt, float scale) : base("Scan pages", scale, 640)
        {
            pages = files.Select(f => new ScanPage { File = f }).ToList();
            ClientSize = new Size(S(720), S(640));
            Controls.Add(new SLabel { Text = "Drag the round handles onto the page's corners. Refill straightens it and turns the paper white.", Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(52)), Size = new Size(S(672), S(22)), BackColor = Theme.Bg, UseMnemonic = false });
            view = new ScanPreview(s) { Location = new Point(S(24), S(80)), Size = new Size(S(672), S(380)) };
            Controls.Add(view);

            int y = 470;
            count = new SLabel { Font = Theme.Body(10f), ForeColor = Theme.Text, Location = new Point(S(24), S(y + 6)), Size = new Size(S(120), S(24)), BackColor = Theme.Bg, UseMnemonic = false };
            Controls.Add(count);
            AddBtn("Previous", 150, y, 96, () => Go(at - 1));
            AddBtn("Next", 252, y, 80, () => Go(at + 1));
            AddBtn("Move earlier", 338, y, 120, () => { if (at > 0) { var p = pages[at]; pages.RemoveAt(at); pages.Insert(at - 1, p); Go(at - 1); } });
            AddBtn("Remove", 464, y, 96, () => { if (pages.Count <= 1) return; pages.RemoveAt(at); Go(Math.Min(at, pages.Count - 1)); });
            AddBtn("Whole photo", 566, y, 130, () => { view.WholePhoto(); });

            y += 46;
            mode = new Segmented(s, "Colour", "Grey", "Black and white") { Location = new Point(S(24), S(y)), Size = new Size(S(360), S(36)) };
            mode.Index = (int)opt.ScanMode;
            Controls.Add(mode);
            ocr = new Toggle("Make the text searchable", s) { Location = new Point(S(400), S(y - 6)), Size = new Size(S(296), S(48)) };
            ocr.On = opt.ScanOcr;
            Controls.Add(ocr);

            y += 60;
            var make = new FlatBtn("Make PDF", s, true) { Location = new Point(S(720 - 24 - 130), S(y)), Width = S(130) };
            make.Click += (o, e) => { view.Commit(); DialogResult = DialogResult.OK; Close(); };
            var cancel = new FlatBtn("Cancel", s) { Location = new Point(S(720 - 24 - 130 - 10 - 110), S(y)), Width = S(110) };
            cancel.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(make); Controls.Add(cancel);
            Shown += (o, e) => Go(0);
        }

        void AddBtn(string text, int x, int y, int w, Action click)
        {
            var b = new FlatBtn(text, s) { Location = new Point(S(x), S(y)), Width = S(w) };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            Controls.Add(b);
        }

        void Go(int i)
        {
            if (pages.Count == 0) return;
            view.Commit();
            at = Math.Max(0, Math.Min(pages.Count - 1, i));
            count.Text = "Page " + (at + 1) + " of " + pages.Count;
            try { view.Show(pages[at]); }
            catch (Exception ex) { Log.Crash(ex); DarkDialog.Tell(this, "Can't open that photo", ex.Message, s); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { view.Clear(); base.OnFormClosed(e); }
    }

    // the photo, fitted, with four corner handles; corners live in the photo's own pixels
    sealed class ScanPreview : Control, IPictured
    {
        readonly float s;
        Bitmap shown;          // a small copy of the photo for drawing
        float scale = 1;       // photo pixels per shown pixel
        Size photo;
        ScanPage page;
        PointF[] q;
        int drag = -1;

        public ScanPreview(float scale) : base()
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Field;
        }
        int S(float v) => (int)Math.Round(v * s);

        public void Show(ScanPage p)
        {
            Clear();
            page = p;
            using (var full = ImageIo.Load(p.File))
            {
                photo = full.Size;
                if (p.Corners == null) p.Corners = Scan.FindCorners(full);
                var fit = ImageIo.Fit(full, 1400);
                shown = ReferenceEquals(fit, full) ? new Bitmap(full) : fit;
            }
            scale = (float)photo.Width / shown.Width;
            q = (PointF[])p.Corners.Clone();
            Invalidate();
        }

        public void WholePhoto()
        {
            if (q == null) return;
            q = new[] { new PointF(0, 0), new PointF(photo.Width - 1, 0), new PointF(photo.Width - 1, photo.Height - 1), new PointF(0, photo.Height - 1) };
            Invalidate();
        }

        public void Commit() { if (page != null && q != null) page.Corners = (PointF[])q.Clone(); }

        public void Clear()
        {
            shown?.Dispose(); shown = null; page = null; q = null; drag = -1;
        }

        // where the photo sits in the control, and the factor from photo pixels to control pixels
        RectangleF Box(out float k)
        {
            k = 0;
            if (shown == null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return RectangleF.Empty;
            float pad = S(14);
            float fw = (ClientSize.Width - 2 * pad) / photo.Width, fh = (ClientSize.Height - 2 * pad) / photo.Height;
            k = Math.Min(fw, fh);
            float w = photo.Width * k, h = photo.Height * k;
            return new RectangleF((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }

        PointF ToScreen(PointF p, RectangleF b, float k) => new PointF(b.X + p.X * k, b.Y + p.Y * k);

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics;
                g.Clear(Theme.Field);
                var b = Box(out float k);
                if (shown == null || k <= 0) return;
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(shown, b);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var pts = q.Select(p => ToScreen(p, b, k)).ToArray();
                using (var shade = new Region(b))
                using (var path = new GraphicsPath())
                {
                    path.AddPolygon(pts);
                    shade.Exclude(path);
                    using (var dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRegion(dim, shade);
                }
                using (var pen = new Pen(Theme.Accent, Math.Max(1.5f, 2 * s))) g.DrawPolygon(pen, pts);
                float r = S(9);
                using (var fill = new SolidBrush(Theme.Accent))
                using (var ring = new Pen(Color.White, Math.Max(1f, 1.5f * s)))
                    foreach (var p in pts) { g.FillEllipse(fill, p.X - r, p.Y - r, 2 * r, 2 * r); g.DrawEllipse(ring, p.X - r, p.Y - r, 2 * r, 2 * r); }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (q == null) return;
            var b = Box(out float k);
            if (k <= 0) return;
            float best = S(22) * S(22);
            drag = -1;
            for (int i = 0; i < 4; i++)
            {
                var p = ToScreen(q[i], b, k);
                float d = (p.X - e.X) * (p.X - e.X) + (p.Y - e.Y) * (p.Y - e.Y);
                if (d < best) { best = d; drag = i; }
            }
            if (drag >= 0) Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (q == null) return;
            var b = Box(out float k);
            if (k <= 0) return;
            if (drag < 0)
            {
                bool near = false;
                foreach (var p in q) { var sp = ToScreen(p, b, k); if (Math.Abs(sp.X - e.X) < S(14) && Math.Abs(sp.Y - e.Y) < S(14)) near = true; }
                Cursor = near ? Cursors.Hand : Cursors.Default;
                return;
            }
            float x = Math.Max(0, Math.Min(photo.Width - 1, (e.X - b.X) / k)), y = Math.Max(0, Math.Min(photo.Height - 1, (e.Y - b.Y) / k));
            q[drag] = new PointF(x, y);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = -1; Capture = false; }

        protected override void Dispose(bool disposing) { if (disposing) Clear(); base.Dispose(disposing); }
    }
}
