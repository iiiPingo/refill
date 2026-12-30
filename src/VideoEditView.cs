using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    static class VideoGlyphs
    {
        public const string Edit = "\uF711", Speed = "\uF712", Size = "\uF713", Sound = "\uF714", Mute = "\uF715";
    }

    // The video and GIF editor inside quick look: the video, a strip of its frames with the two ends to drag, the times,
    // a row of tools and a row with what to save it as. One clip, cut and resized; no more than that.
    sealed class VideoEditView : Control, IGlassy
    {
        readonly float s;
        readonly VideoEditState st;
        readonly QuickLookRequest req;
        public event Action Left, Told;
        public VideoEditState State => st;
        int S(float v) => (int)Math.Round(v * s);

        readonly Font fWord, fTime, fSmall;
        readonly FlatBtn crop, rotate, speed, sound, size, done, save, replace, cancel, get, playBtn, undo, reset, whole;
        readonly FlatBtn[] ratios;
        readonly Segmented format;
        readonly DarkBox box;
        int typing = -1;                          // 0 the start is being typed, 1 the end
        static readonly string[] RatioNames = { "Free", "1:1", "16:9", "9:16" };

        Rectangle preview, strip, startBox, endBox, middle, kept, bar, makes;
        public const string PlayGlyph = "\uE768", PauseGlyph = "\uE769";

        public VideoEditView(float scale, QuickLookRequest request)
        {
            s = scale; req = request; st = request.Video;
            st.View = this;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Card; AccessibleName = "Video editor";
            fWord = Theme.Word(10f); fTime = Theme.UiSemi(10f); fSmall = Theme.Body(9f);

            FlatBtn Button(string text, string glyph, Action click, bool primary = false)
            {
                var b = new FlatBtn(text, s, primary) { TakesFocus = false, BackColor = BackColor, Glyph = glyph, Visible = false };
                b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
                Controls.Add(b);
                return b;
            }
            crop = Button("Crop", EditGlyphs.Crop, ToggleCrop);
            rotate = Button("Rotate", EditGlyphs.Rotate, Rotate);
            speed = Button("Speed 1x", VideoGlyphs.Speed, SpeedMenu);
            sound = Button("Sound on", VideoGlyphs.Sound, ToggleSound);
            size = Button("Original size", VideoGlyphs.Size, SizeMenu);
            ratios = RatioNames.Select((n, i) => Button(n, null, () => SetRatio(i))).ToArray();
            foreach (var r in ratios) r.Chip = true;
            done = Button("Done", null, ToggleCrop);
            whole = Button("Reset", null, WholePicture);
            foreach (var b in new[] { crop, rotate, speed, sound, size }) { b.Chip = true; b.Paired = true; }   // changed: a quiet pill; Save stays the one bright button
            playBtn = Button("", PlayGlyph, TogglePlay);
            undo = Button("Undo", null, Undo);
            reset = Button("Reset", null, ResetAll);
            save = Button("Save copy", null, () => Save(null), true);
            replace = Button("Replace", null, () => Save(null, true));
            cancel = Button("Cancel", null, CancelSave);
            get = Button("Download", null, GetFfmpeg, true);
            format = new Segmented(s, "MP4", "GIF", "Under 10 MB") { BackColor = BackColor, Visible = false };
            format.Picked += i => Change(p => p.Format = (ClipFormat)i);
            Controls.Add(format);
            box = new DarkBox(s) { Visible = false, BackColor = BackColor };
            box.Box.LostFocus += (o, e) => EndType(true);
            Controls.Add(box);
            play.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); StopPlaying(); } };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                StopPlaying(false);
                play.Dispose(); sound_?.Dispose(); sound_ = null;
                if (st.View == this) st.View = null;
                tex.Dispose(); canvas?.Dispose(); turned?.Dispose(); canvas = turned = null;
                fWord.Dispose(); fTime.Dispose(); fSmall.Dispose();
            }
            base.Dispose(disposing);
        }

        bool Can => st.Info != null && st.Problem == null;

        public string Info
        {
            get
            {
                if (st.Missing) return "Editing needs ffmpeg";
                if (st.Problem != null) return "";
                if (st.Info == null) return "Opening the video…";
                var from = new Size(st.Info.W, st.Info.H); var to = st.Plan.OutSize(st.Info);
                return from.Width + " × " + from.Height + (to != from ? " → " + to.Width + " × " + to.Height : "") + " · " + ClipPlan.Time(Math.Round(st.Info.Seconds)) + " · the original stays unless you press Replace";
            }
        }

        // ------------------------------------------------------------ where things are
        public void Changed()
        {
            if (IsDisposed) return;
            Arrange();
            Redraw();
            Told?.Invoke();
        }
        void Redraw() { drawn = false; Invalidate(); }

        // a button whose capsule (not its box) starts at x and is this wide, so every edge lines up with the rest
        static int BoxFor(int seen, out int inset)
        {
            inset = FlatBtn.BumpRoom(seen);
            inset = FlatBtn.BumpRoom(seen + 2 * inset + 1);
            return seen + 2 * inset + 1;
        }
        void Place(FlatBtn b, int x, int y, int seen) { int w = BoxFor(seen, out int inset); b.SetBounds(x - inset, y, w, S(36)); }

        // one set of numbers for every row: a left line, a right line, one height, one gap
        void Arrange()
        {
            if (Width < 2 || Height < 2) return;
            bool can = Can, cropping = can && st.Cropping;
            int left = S(10), right = Width - S(10), h = S(36), gap = S(10), between = S(8);
            int foot = Height - S(6) - h, tools = foot - gap - h, times = tools - gap - h;
            strip = new Rectangle(left, times - gap - S(54), Math.Max(1, right - left), S(54));
            preview = new Rectangle(left, 0, strip.Width, Math.Max(S(40), strip.Y - gap));
            bar = new Rectangle(left, foot - S(7), strip.Width, S(3));

            var p = st.Plan;
            if (can)
            {
                crop.Primary = p.Crop != new RectangleF(0, 0, 1, 1) || cropping;
                rotate.Primary = p.Turn != 0;
                speed.Primary = p.Speed != 1;
                sound.Primary = !p.Sound;
                speed.Text = "Speed " + p.Speed.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "x";
                sound.Text = p.Sound ? "Sound on" : "Sound off";
                sound.Glyph = p.Sound ? VideoGlyphs.Sound : VideoGlyphs.Mute;
                var px = p.CropPixels(st.Info);
                bool asIs = p.Format == ClipFormat.Gif ? p.GifWidth == 0 || p.GifWidth >= px.Width : p.Size == 0 || p.Size >= Math.Min(px.Width, px.Height);
                size.Primary = !asIs;
                size.Text = "Size: " + (asIs ? "Original" : p.Format == ClipFormat.Gif ? p.GifWidth + " wide" : p.Size + "p");
                for (int i = 0; i < ratios.Length; i++) ratios[i].Primary = i == st.Ratio;
                format.Index = (int)p.Format;
            }
            playBtn.Glyph = play.Enabled ? PauseGlyph : PlayGlyph;
            playBtn.AccessibleName = play.Enabled ? "Pause" : "Play";

            // the times row: play, start to end; how much is kept, Undo and Reset at the right line
            int round = h - S(3);
            Place(playBtn, left, times, round);
            int boxW = Ux.Wide(st.Info != null && st.Info.Seconds >= 3600 ? "0:00:00.00" : "00:00.00", fTime) + S(12);
            startBox = new Rectangle(left + round + between, times + S(2), boxW, h - S(4));
            endBox = new Rectangle(startBox.Right + Ux.Wide("to", fSmall) + S(16), startBox.Y, boxW, startBox.Height);
            int small = Ux.Wide("Reset", fWord) + S(28);
            Place(reset, right - small, times, small);
            Place(undo, right - small - between - small, times, small);
            int keptW = Ux.Wide("00:00 kept, 00:00 at 1.5x", fSmall) + S(4), keptRight = right - 2 * small - between - S(12);
            kept = new Rectangle(keptRight - keptW, startBox.Y, keptW, startBox.Height);
            middle = new Rectangle(endBox.Right + S(12), times, Math.Max(1, kept.X - endBox.Right - S(16)), h);
            foreach (var b in new[] { playBtn, undo, reset }) b.Visible = can;
            playBtn.Enabled = !st.Busy && !cropping;
            undo.Enabled = !st.Busy && st.Steps.Any(x => !x.Item1.Same(st.Plan));
            reset.Enabled = !st.Busy && st.Dirty;
            reset.Visible = can && !cropping;   // cropping has its own Reset, for the frame alone

            // the tools: from the left line, each as wide as the longest thing it can say
            int Wide(params string[] longest) => longest.Max(x => Ux.Wide(x, fWord)) + S(44);
            var row = new List<(FlatBtn b, int w)>();
            if (cropping)
            {
                foreach (var r in ratios) row.Add((r, Ux.Wide(r.Text, fWord) + S(30)));
                row.Add((whole, Ux.Wide("Reset", fWord) + S(30)));
                row.Add((done, Ux.Wide("Done", fWord) + S(36)));
            }
            else if (can)
            {
                row.Add((crop, Wide("Crop")));
                row.Add((rotate, Wide("Rotate")));
                row.Add((speed, Wide("Speed 1.5x")));
                if (st.Info.Audio && p.Format != ClipFormat.Gif) row.Add((sound, Wide("Sound off")));
                row.Add((size, Wide("Size: Original", "Size: 1080p", "Size: 640 wide")));
            }
            int all = row.Sum(x => x.w) + between * Math.Max(0, row.Count - 1);
            float squeeze = all > strip.Width ? (strip.Width - between * (row.Count - 1)) / (float)Math.Max(1, row.Sum(x => x.w)) : 1;
            int x0 = left;
            foreach (var (b, w) in row) { Place(b, x0, tools, (int)(w * squeeze)); x0 += (int)(w * squeeze) + between; }
            foreach (var b in new[] { crop, rotate, speed, sound, size, done, whole }.Concat(ratios)) { b.Visible = row.Any(x => x.b == b); b.Enabled = !st.Busy; b.Invalidate(); }

            // what to save it as, what that makes, Save
            format.Visible = can;
            format.Enabled = !st.Busy;
            format.SetBounds(left, foot, Math.Min(format.SnugWidth, Math.Max(S(120), strip.Width - S(240))), h);
            int saveW = S(128);
            save.Visible = can; save.Enabled = !st.Busy;
            Place(save, right - saveW, foot, saveW);
            int repW = S(96), both = saveW + between + repW;
            replace.Visible = can; replace.Enabled = !st.Busy;
            Place(replace, right - both, foot, repW);
            cancel.Visible = can && st.Busy;
            Place(cancel, right - both - between - S(96), foot, S(96));
            int from = format.Right + S(12), to = right - both - S(14) - (st.Busy ? S(96) + between : 0);
            makes = new Rectangle(from, foot, Math.Max(1, to - from), h);
            get.Visible = st.Missing;
            get.Enabled = !st.Getting;
            get.Text = st.Getting ? "Downloading\u2026" : "Download";
            get.SetBounds((Width - S(160)) / 2, preview.Y + preview.Height / 2 + S(8), S(160), S(34));
            if (typing >= 0) box.Bounds = Rectangle.Inflate(typing == 0 ? startBox : endBox, S(2), 0);
            foreach (var c in new Control[] { format, save, replace, get, playBtn, undo, reset }) c.Invalidate();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); Redraw(); }

        // ------------------------------------------------------------ the picture, the strip and the crop, drawn as one
        Bitmap canvas, turned; Bitmap turnedOf; int turnedBy;
        readonly LookTex tex = new LookTex();
        bool drawn, sent;
        RectangleF picture;                       // where the whole turned picture, or the kept part of it, is on screen

        Bitmap Frame => playFrame ?? st.Still;

        void Draw()
        {
            var z = new Size(Width, Math.Max(1, strip.Bottom));
            if (z.Width < 2 || drawn && canvas != null && canvas.Size == z) return;
            if (canvas == null || canvas.Size != z) { canvas?.Dispose(); canvas = new Bitmap(z.Width, z.Height, PixelFormat.Format32bppPArgb); }
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                if (Can)
                {
                    DrawPicture(g);
                    DrawStrip(g);
                }
            }
            drawn = true; sent = false;
        }

        Bitmap Turned(Bitmap frame)
        {
            if (st.Plan.Turn == 0) return frame;
            if (turned != null && ReferenceEquals(turnedOf, frame) && turnedBy == st.Plan.Turn) return turned;
            turned?.Dispose();
            turned = new Bitmap(frame);
            turned.RotateFlip(st.Plan.Turn == 1 ? RotateFlipType.Rotate90FlipNone : st.Plan.Turn == 2 ? RotateFlipType.Rotate180FlipNone : RotateFlipType.Rotate270FlipNone);
            turnedOf = frame; turnedBy = st.Plan.Turn;
            return turned;
        }

        RectangleF Fit(RectangleF area, float w, float h)
        {
            float k = Math.Min(Math.Min(area.Width / w, area.Height / h), 3);
            return new RectangleF((float)Math.Round(area.X + (area.Width - w * k) / 2), (float)Math.Round(area.Y + (area.Height - h * k) / 2), (float)Math.Round(w * k), (float)Math.Round(h * k));
        }

        void DrawPicture(Graphics g)
        {
            var t = st.Plan.Turned(st.Info);
            RectangleF area = preview;
            var c = st.Plan.Crop;
            if (st.Cropping) { area.Inflate(-S(10), -S(10)); picture = Fit(area, t.Width, t.Height); }
            else
            {
                var px = st.Plan.CropPixels(st.Info);
                picture = Fit(area, px.Width, px.Height);
            }
            var frame = Frame;
            if (frame == null) return;
            var from = Turned(frame);
            g.InterpolationMode = play.Enabled ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var src = st.Cropping ? new RectangleF(0, 0, from.Width, from.Height) : new RectangleF(c.X * from.Width, c.Y * from.Height, c.Width * from.Width, c.Height * from.Height);
            using (var wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(from, Rectangle.Round(picture), src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
            }
            if (!st.Cropping) return;

            var on = CropOnScreen();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var dim = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
            {
                g.FillRectangle(dim, picture.X, picture.Y, picture.Width, on.Y - picture.Y);
                g.FillRectangle(dim, picture.X, on.Bottom, picture.Width, picture.Bottom - on.Bottom);
                g.FillRectangle(dim, picture.X, on.Y, on.X - picture.X, on.Height);
                g.FillRectangle(dim, on.Right, on.Y, picture.Right - on.Right, on.Height);
            }
            using (var thin = new Pen(Color.FromArgb(90, 255, 255, 255), 1))
                for (int i = 1; i < 3; i++)
                {
                    g.DrawLine(thin, on.X + on.Width * i / 3, on.Y, on.X + on.Width * i / 3, on.Bottom);
                    g.DrawLine(thin, on.X, on.Y + on.Height * i / 3, on.Right, on.Y + on.Height * i / 3);
                }
            using (var line = new Pen(Color.White, Math.Max(1.5f, 1.5f * s))) g.DrawRectangle(line, on.X, on.Y, on.Width, on.Height);
            using (var dark = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                for (int hx = -1; hx <= 1; hx++)
                    for (int hy = -1; hy <= 1; hy++)
                    {
                        if (hx == 0 && hy == 0) continue;
                        var at = HandleAt(on, hx, hy);
                        float r = S(hx != 0 && hy != 0 ? 6 : 4.5f);
                        g.FillEllipse(dark, at.X - r - s, at.Y - r - s, 2 * (r + s), 2 * (r + s));
                        g.FillEllipse(Brushes.White, at.X - r, at.Y - r, 2 * r, 2 * r);
                    }
        }

        RectangleF CropOnScreen()
        {
            var c = st.Plan.Crop;
            return new RectangleF(picture.X + c.X * picture.Width, picture.Y + c.Y * picture.Height, c.Width * picture.Width, c.Height * picture.Height);
        }
        static PointF HandleAt(RectangleF r, int hx, int hy) => new PointF(r.X + r.Width * (hx + 1) / 2, r.Y + r.Height * (hy + 1) / 2);

        float HandleW => S(12);
        RectangleF Track => new RectangleF(strip.X + HandleW, strip.Y + S(3), Math.Max(1, strip.Width - 2 * HandleW), strip.Height - S(6));
        float XOf(double t) => Track.X + (float)(t / Math.Max(.001, st.Info.Seconds)) * Track.Width;
        double TimeAt(float x) => Math.Max(0, Math.Min(st.Info.Seconds, (x - Track.X) / Track.Width * st.Info.Seconds));

        void DrawStrip(Graphics g)
        {
            var t = Track;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            var was = g.Save();
            using (var round = Kit.Round(t, S(6))) g.SetClip(round);
            using (var empty = new SolidBrush(Color.FromArgb(28, 255, 255, 255))) g.FillRectangle(empty, t);
            float each = t.Width / st.Thumbs.Length;
            for (int i = 0; i < st.Thumbs.Length; i++)
            {
                var b = st.Thumbs[i];
                if (b == null) continue;
                var to = new RectangleF(t.X + i * each, t.Y, each + 1, t.Height);
                // filled, its middle kept
                float k = Math.Max(to.Width / b.Width, to.Height / b.Height), sw = to.Width / k, sh = to.Height / k;
                g.DrawImage(b, to, new RectangleF((b.Width - sw) / 2, (b.Height - sh) / 2, sw, sh), GraphicsUnit.Pixel);
            }
            float a = XOf(st.Plan.Start), z = XOf(st.Plan.End);
            using (var cut = new SolidBrush(Color.FromArgb(175, 0, 0, 0)))
            {
                g.FillRectangle(cut, t.X, t.Y, a - t.X, t.Height);
                g.FillRectangle(cut, z, t.Y, t.Right - z, t.Height);
            }
            g.Restore(was);
            var accent = Theme.Accent;
            using (var edge = new Pen(accent, Math.Max(2, 2 * s)))
            {
                g.DrawLine(edge, a, t.Y, z, t.Y);
                g.DrawLine(edge, a, t.Bottom, z, t.Bottom);
            }
            foreach (var h in new[] { StartHandle, EndHandle })
            {
                Kit.Fill(g, h, S(4), accent);
                Kit.Fill(g, new RectangleF(h.X + h.Width / 2 - s, h.Y + h.Height / 2 - S(9), 2 * Math.Max(1, s), S(18)), s, Kit.Ink(accent));
            }
            float at = XOf(st.Head);
            Kit.Fill(g, new RectangleF(at - 2.5f * s, strip.Y, 5 * s, strip.Height), 2.5f * s, Color.FromArgb(150, 0, 0, 0));
            Kit.Fill(g, new RectangleF(at - 1.25f * s, strip.Y + s, 2.5f * s, strip.Height - 2 * s), 1.25f * s, Color.White);
        }
        // the handles stand outside the kept part, so they never lie over each other however short it is
        RectangleF StartHandle => new RectangleF(XOf(st.Plan.Start) - HandleW, Track.Y - s, HandleW, Track.Height + 2 * s);
        RectangleF EndHandle => new RectangleF(XOf(st.Plan.End), Track.Y - s, HandleW, Track.Height + 2 * s);

        // ------------------------------------------------------------ the words
        string Middle(out Color colour)
        {
            colour = Theme.Sub;
            if (st.Busy) return st.Progress > 0 ? "Saving… " + (int)(st.Progress * 100) + "%" : "Saving…";
            if (st.Said != null) { colour = Theme.Text; return st.Said; }
            if (st.Cropping) return "Drag the frame";
            if (st.Plan.Format == ClipFormat.Gif && st.Plan.OutSeconds > 15) { colour = Theme.Text; return "A very large GIF. Under 15 s works best."; }
            return "";
        }
        string Kept => st.Plan.Speed == 1 ? ClipPlan.Length(st.Plan.Kept) + " kept" : ClipPlan.Length(st.Plan.Kept) + " kept, " + ClipPlan.Length(st.Plan.OutSeconds) + " at " + st.Plan.Speed.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "x";
        string Instead => st.Missing ? "Editing videos needs Media (ffmpeg), about 90 MB, once." : st.Problem ?? (st.Info == null ? "Opening…" : null);

        const TextFormatFlags Mid = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        const TextFormatFlags Wrap = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        const TextFormatFlags Rightward = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

        void Words(Action<RectangleF, float, Color> fill, Action<string, Font, Rectangle, Color, TextFormatFlags> text)
        {
            var instead = Instead;
            if (instead != null) { text(instead, fWord, new Rectangle(0, preview.Y + preview.Height / 2 - S(34), Width, S(34)), Theme.Sub, Mid); return; }
            foreach (var r in new[] { startBox, endBox }) fill(r, S(6), Color.FromArgb(22, 255, 255, 255));
            text(ClipPlan.Time(st.Plan.Start), fTime, startBox, Theme.Text, Mid);
            text("to", fSmall, Rectangle.FromLTRB(startBox.Right, startBox.Y, endBox.X, startBox.Bottom), Theme.Sub, Mid);
            text(ClipPlan.Time(st.Plan.End), fTime, endBox, Theme.Text, Mid);
            text(Kept, fSmall, kept, Theme.Sub, Rightward);
            if (!st.Busy) text(st.Plan.Makes(st.Info, st.Bytes), fSmall, makes, Theme.Sub, Rightward);
            string mid = Middle(out var colour);
            if (mid.Length > 0) text(mid, fSmall, middle, colour, Wrap);
            if (st.Busy)
            {
                fill(bar, bar.Height / 2f, Color.FromArgb(40, 255, 255, 255));
                if (st.Progress > 0) fill(new RectangleF(bar.X, bar.Y, (float)(bar.Width * Math.Min(1, st.Progress)), bar.Height), bar.Height / 2f, Theme.Accent);
            }
        }

        void IGlassy.Compose(GlassPen p)
        {
            Draw();
            if (canvas != null && Can)
            {
                if (!sent) { tex.Anew(); sent = true; }
                p.Whole(tex.Take(p, canvas), new RectangleF(0, 0, canvas.Width, canvas.Height));
            }
            Words((r, rad, c) => p.Fill(r, rad, c), (t, f, r, c, how) => p.Text(t, f, r, c, how));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Draw();
            if (canvas != null && Can) g.DrawImageUnscaled(canvas, 0, 0);
            Words((r, rad, c) => Kit.Fill(g, r, rad, c), (t, f, r, c, how) => Ux.Text(g, t, f, r, c, how));
        }

        // ------------------------------------------------------------ changes
        void Change(Action<ClipPlan> what)
        {
            if (!Can || st.Busy) return;
            bool playing = play.Enabled;
            StopPlaying();
            Remember();
            what(st.Plan);
            st.Said = null;
            st.Want();
            Changed();
            if (playing) Play();
        }

        // before every change, so Undo can go back through them
        void Remember()
        {
            var top = st.Steps.Count > 0 ? st.Steps.Peek() : null;
            if (top == null || !top.Item1.Same(st.Plan)) st.Steps.Push(Tuple.Create(st.Plan.Copy(), st.Ratio));
        }

        public void Undo()
        {
            if (!Can || st.Busy) return;
            EndType(true); StopPlaying();
            while (st.Steps.Count > 0)
            {
                var was = st.Steps.Pop();
                if (was.Item1.Same(st.Plan)) continue;   // a press that changed nothing is not a step
                st.Plan = was.Item1; st.Ratio = was.Item2;
                break;
            }
            After();
        }

        void ResetAll()
        {
            if (!Can || st.Busy) return;
            EndType(true); StopPlaying(); Remember();
            st.Plan = st.First.Copy(); st.Ratio = 0;
            After();
        }

        // Reset while cropping: the whole picture again
        void WholePicture() { st.Ratio = 0; Change(p => p.Crop = new RectangleF(0, 0, 1, 1)); }

        void After()
        {
            st.Said = null;
            st.Head = Math.Max(st.Plan.Start, Math.Min(st.Plan.End, st.Head));
            if (!st.Plan.Heard(st.Info)) { sound_?.Dispose(); sound_ = null; }
            st.Want();
            Changed();
        }

        void ToggleCrop()
        {
            if (!Can || st.Busy) return;
            EndType(true);
            st.Cropping = !st.Cropping;
            Changed();
        }

        public void Rotate() => Change(p =>
        {
            p.TurnRight();
            if (st.Ratio == 2) st.Ratio = 3; else if (st.Ratio == 3) st.Ratio = 2;
        });

        double Aspect(int ratio) => ratio == 1 ? 1 : ratio == 2 ? 16 / 9.0 : 9 / 16.0;

        // the largest frame of that shape, about the middle of the one there now
        public void SetRatio(int i)
        {
            st.Ratio = i;
            Change(p =>
            {
                if (i == 0) return;
                var t = p.Turned(st.Info);
                double a = Aspect(i), w = t.Width, h = w / a;
                if (h > t.Height) { h = t.Height; w = h * a; }
                float fw = (float)(w / t.Width), fh = (float)(h / t.Height), cx = p.Crop.X + p.Crop.Width / 2, cy = p.Crop.Y + p.Crop.Height / 2;
                p.Crop = new RectangleF(Math.Max(0, Math.Min(1 - fw, cx - fw / 2)), Math.Max(0, Math.Min(1 - fh, cy - fh / 2)), fw, fh);
            });
        }

        void PopUnder(ToolStripDropDown m, Control under) => m.PopAt(under.PointToScreen(new Point(0, under.Height + S(4))));

        void SpeedMenu()
        {
            var m = Menus.Make(s);
            foreach (var v in ClipPlan.Speeds) { var to = v; m.Item(v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "x", () => Change(p => p.Speed = to), s, st.Plan.Speed == v); }
            PopUnder(m, speed);
        }

        void ToggleSound()
        {
            Change(p => p.Sound = !p.Sound);
            if (!st.Plan.Sound) { sound_?.Dispose(); sound_ = null; }
        }

        void SizeMenu()
        {
            var m = Menus.Make(s);
            var p0 = st.Plan; var px = p0.CropPixels(st.Info);
            if (p0.Format == ClipFormat.Gif)
            {
                m.Head("Width", s);
                m.Item("Original (" + px.Width + ")", () => Change(p => p.GifWidth = 0), s, p0.GifWidth == 0 || p0.GifWidth >= px.Width);
                foreach (var w in ClipPlan.GifWidths.Where(w => w < px.Width)) { var to = w; m.Item(w + " wide", () => Change(p => p.GifWidth = to), s, p0.GifWidth == w); }
                m.Head("Frames a second", s);
                foreach (var f in ClipPlan.GifRates) { var to = f; m.Item(f + " fps", () => Change(p => p.GifFps = to), s, p0.GifFps == f); }
            }
            else
            {
                int side = Math.Min(px.Width, px.Height);
                m.Item("Original (" + px.Width + " × " + px.Height + ")", () => Change(p => p.Size = 0), s, p0.Size == 0 || p0.Size >= side);
                foreach (var v in ClipPlan.Sizes.Where(v => v < side)) { var to = v; m.Item(v + "p", () => Change(p => p.Size = to), s, p0.Size == v); }
            }
            PopUnder(m, size);
        }

        // ------------------------------------------------------------ typing a time
        void BeginType(int which)
        {
            EndType(true); StopPlaying();
            typing = which;
            box.Box.Text = ClipPlan.Time(which == 0 ? st.Plan.Start : st.Plan.End);
            box.Bounds = Rectangle.Inflate(which == 0 ? startBox : endBox, S(2), S(3));
            box.Visible = true; box.BringToFront();
            box.Box.Focus(); box.Box.SelectAll();
        }

        public void EndType(bool keep)
        {
            if (typing < 0) return;
            int which = typing; typing = -1;
            string text = box.Box.Text;
            box.Visible = false;
            if (keep && ClipPlan.ReadTime(text, out double t)) SetEnd(which, t);
            if (!IsDisposed && IsHandleCreated) Focus();
        }

        double Snap(double t)
        {
            if (t >= st.Info.Seconds - .5 / st.Info.Fps) return st.Info.Seconds;
            return Math.Max(0, Math.Round(t * st.Info.Fps) / st.Info.Fps);
        }

        // never less than a tenth of a second between the two
        public void SetEnd(int which, double t)
        {
            if (!Can || st.Busy) return;
            if (drag == Drag.None) Remember();   // a drag is one step, remembered as it starts
            var p = st.Plan;
            if (which == 0) { p.Start = Math.Max(0, Math.Min(Snap(t), p.End - ClipPlan.Least)); st.Head = p.Start; }
            else { p.End = Math.Min(st.Info.Seconds, Math.Max(Snap(t), p.Start + ClipPlan.Least)); st.Head = p.End; }
            st.Said = null;
            st.Want();
            Changed();
        }

        public void SetHead(double t)
        {
            if (!Can) return;
            st.Head = Math.Max(0, Math.Min(st.Info.Seconds, t));
            st.Want();
            Redraw();
        }

        // ------------------------------------------------------------ playing the kept part, round and round
        readonly Timer play = new Timer { Interval = 15 };
        readonly Stopwatch clock = new Stopwatch(), waited = new Stopwatch();
        ClipFrames.Stream_ stream;
        ClipSound sound_;
        Bitmap playFrame;
        double runFrom, runFps;
        bool running;
        public bool Playing => play.Enabled;

        public void Play()
        {
            if (!Can || st.Busy || st.Exe == null) return;
            EndType(true);
            var p = st.Plan;
            Run(st.Head >= p.Start - .001 && st.Head < p.End - 1 / st.Info.Fps ? st.Head : p.Start);
            play.Start();
            Arrange();
        }

        void Run(double from)
        {
            stream?.Dispose(); sound_?.Pause();
            var p = st.Plan;
            runFrom = from; runFps = Math.Max(1, Math.Min(st.Info.Fps, 30 / p.Speed));
            stream = new ClipFrames.Stream_(st.Exe, st.Path, from, p.End - from, st.PreviewSize, runFps);
            if (sound_ == null && p.Heard(st.Info)) sound_ = new ClipSound(st.Path);
            running = false;
            waited.Restart();
        }

        void Tick()
        {
            if (stream == null) { StopPlaying(); return; }
            var p = st.Plan;
            if (!running)
            {
                if (!stream.Any) { if (stream.Over || waited.ElapsedMilliseconds > 8000) StopPlaying(); return; }
                if (sound_ != null && !sound_.Ready && !sound_.Dead && waited.ElapsedMilliseconds < 1500) return;
                if (p.Heard(st.Info)) sound_?.Play(runFrom, p.Speed);
                clock.Restart(); running = true;
            }
            double t = runFrom + clock.Elapsed.TotalSeconds * p.Speed;
            // round again, but never more than twice a second: a clip of a few frames would start ffmpeg non-stop
            if (t >= p.End) { if (clock.Elapsed.TotalSeconds >= .5) Run(p.Start); return; }
            st.Head = t;
            var next = stream.Due((int)((t - runFrom) * runFps));
            if (next != null) { var old = playFrame; playFrame = next; turnedOf = null; old?.Dispose(); }
            Redraw();
        }

        public void StopPlaying(bool show = true)
        {
            play.Stop();
            stream?.Dispose(); stream = null;
            sound_?.Pause();
            if (playFrame != null)
            {
                if (st.Gone) playFrame.Dispose(); else st.Shown(playFrame);
                playFrame = null; turnedOf = null;
            }
            if (show && !st.Gone && Can) { st.Want(); Arrange(); Redraw(); }
        }

        // ------------------------------------------------------------ mouse
        enum Drag { None, Start, End, Head, Crop }
        Drag drag;
        float grab;                               // the pointer's place against the edge it holds
        int cropX, cropY; bool moving;
        PointF downAt; RectangleF downCrop;

        bool CropHit(Point at, out int hx, out int hy, out bool move)
        {
            hx = hy = 0; move = false;
            var on = CropOnScreen();
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                {
                    if (x == 0 && y == 0) continue;
                    var h = HandleAt(on, x, y);
                    if (Math.Abs(h.X - at.X) <= S(12) && Math.Abs(h.Y - at.Y) <= S(12)) { hx = x; hy = y; return true; }
                }
            move = on.Contains(at);
            return move;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (typing >= 0) EndType(true);
            Focus();
            if (e.Button != MouseButtons.Left || !Can || st.Busy) return;
            if (Rectangle.Inflate(strip, 0, S(3)).Contains(e.Location))
            {
                StopPlaying();
                var a = StartHandle; var z = EndHandle;
                if (e.X >= a.X - S(6) && e.X <= a.Right + S(2)) { Remember(); drag = Drag.Start; grab = e.X - XOf(st.Plan.Start); st.Head = st.Plan.Start; }
                else if (e.X >= z.X - S(2) && e.X <= z.Right + S(6)) { Remember(); drag = Drag.End; grab = e.X - XOf(st.Plan.End); st.Head = st.Plan.End; }
                else { drag = Drag.Head; SetHead(Snap(TimeAt(e.X))); return; }
                st.Said = null; st.Want(); Redraw();
                return;
            }
            if (st.Cropping && CropHit(e.Location, out cropX, out cropY, out moving)) { Remember(); drag = Drag.Crop; downAt = e.Location; downCrop = st.Plan.Crop; return; }
            if (startBox.Contains(e.Location)) { BeginType(0); return; }
            if (endBox.Contains(e.Location)) { BeginType(1); return; }
            if (!st.Cropping && picture.Contains(e.Location)) TogglePlay();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag == Drag.Start) SetEnd(0, TimeAt(e.X - grab));
            else if (drag == Drag.End) SetEnd(1, TimeAt(e.X - grab));
            else if (drag == Drag.Head) SetHead(Snap(TimeAt(e.X)));
            else if (drag == Drag.Crop) DragCrop(e.Location);
            else
            {
                var want = Cursors.Default;
                if (Can && !st.Busy)
                {
                    if (strip.Contains(e.Location)) want = Math.Abs(e.X - StartHandle.X - HandleW / 2) <= S(9) || Math.Abs(e.X - EndHandle.X - HandleW / 2) <= S(9) ? Cursors.SizeWE : Cursors.Hand;
                    else if (startBox.Contains(e.Location) || endBox.Contains(e.Location)) want = Cursors.IBeam;
                    else if (st.Cropping && CropHit(e.Location, out int hx, out int hy, out bool mv)) want = mv ? Cursors.SizeAll : hx == 0 ? Cursors.SizeNS : hy == 0 ? Cursors.SizeWE : hx == hy ? Cursors.SizeNWSE : Cursors.SizeNESW;
                    else if (!st.Cropping && picture.Contains(e.Location)) want = Cursors.Hand;
                }
                Cursor = want;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool was = drag != Drag.None;
            drag = Drag.None;
            if (was) Changed();
        }

        void DragCrop(Point at)
        {
            if (picture.Width < 2 || picture.Height < 2) return;
            float dx = (at.X - downAt.X) / picture.Width, dy = (at.Y - downAt.Y) / picture.Height;
            var t = st.Plan.Turned(st.Info);
            var r = downCrop;
            if (moving) r.Location = new PointF(Math.Max(0, Math.Min(1 - r.Width, r.X + dx)), Math.Max(0, Math.Min(1 - r.Height, r.Y + dy)));
            else r = Resize(r, cropX, cropY, dx, dy, st.Ratio == 0 ? 0 : (float)(Aspect(st.Ratio) * t.Height / t.Width), Math.Min(1f, 16f / t.Width), Math.Min(1f, 16f / t.Height));
            st.Plan.Crop = r;
            st.Said = null;
            Redraw();
        }

        // dragged by a corner or a side. shape: width over height in the picture's fractions (0: any). Never outside the picture
        public static RectangleF Resize(RectangleF r, int hx, int hy, float dx, float dy, float shape, float leastW, float leastH)
        {
            float left = r.X, top = r.Y, right = r.Right, bottom = r.Bottom;
            if (shape <= 0)
            {
                if (hx < 0) left = Math.Max(0, Math.Min(right - leastW, left + dx));
                if (hx > 0) right = Math.Min(1, Math.Max(left + leastW, right + dx));
                if (hy < 0) top = Math.Max(0, Math.Min(bottom - leastH, top + dy));
                if (hy > 0) bottom = Math.Min(1, Math.Max(top + leastH, bottom + dy));
                return RectangleF.FromLTRB(left, top, right, bottom);
            }
            // the far corner or side stays; a side drag grows about the middle of the other way
            float ax = hx < 0 ? right : left, ay = hy < 0 ? bottom : top, cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            float w = hx == 0 ? (r.Height + hy * dy) * shape : r.Width + hx * dx;
            float maxW = hx < 0 ? ax : hx > 0 ? 1 - ax : 2 * Math.Min(cx, 1 - cx);
            float maxH = hy < 0 ? ay : hy > 0 ? 1 - ay : 2 * Math.Min(cy, 1 - cy);
            float most = Math.Min(maxW, maxH * shape), least = Math.Min(most, Math.Max(leastW, leastH * shape));
            w = Math.Max(least, Math.Min(most, w));
            float h = w / shape;
            float x = hx < 0 ? ax - w : hx > 0 ? ax : cx - w / 2;
            float y = hy < 0 ? ay - h : hy > 0 ? ay : cy - h / 2;
            return new RectangleF(x, y, w, h);
        }

        // ------------------------------------------------------------ keys
        void TogglePlay() { if (play.Enabled) StopPlaying(); else Play(); }

        public bool HandleKey(Keys k, bool held)
        {
            if (typing >= 0)
            {
                if (k == Keys.Enter || k == Keys.Tab) { EndType(true); return true; }
                if (k == Keys.Escape) { EndType(false); return true; }
                return false;   // for the box
            }
            if (k == Keys.Escape) { if (!held) { if (Can && st.Cropping && !st.Busy) ToggleCrop(); else Leave(); } return true; }
            if (!Can || st.Busy) return true;
            double frame = 1 / st.Info.Fps;
            switch (k)
            {
                case Keys.Space: case Keys.K: if (!held) TogglePlay(); break;
                case Keys.Left: case Keys.Right: StopPlaying(); SetHead((Math.Round(st.Head / frame) + (k == Keys.Left ? -1 : 1)) * frame); break;
                case Keys.Shift | Keys.Left: case Keys.Shift | Keys.Right: StopPlaying(); SetHead(st.Head + ((k & Keys.KeyCode) == Keys.Left ? -1 : 1)); break;
                case Keys.Home: StopPlaying(); SetHead(st.Plan.Start); break;
                case Keys.End: StopPlaying(); SetHead(st.Plan.End); break;
                case Keys.I: StopPlaying(); SetEnd(0, st.Head); break;
                case Keys.O: StopPlaying(); SetEnd(1, st.Head); break;
                case Keys.Enter: if (st.Cropping) ToggleCrop(); break;
                case Keys.Control | Keys.S: Save(null); break;
                case Keys.Control | Keys.Z: if (!held) Undo(); break;
            }
            return true;
        }

        // ------------------------------------------------------------ leaving
        // Esc, the X, the mouse's back button. While it is saving they stop the save and the editor stays
        public void Leave()
        {
            EndType(true);
            if (st.Busy) { CancelSave(); return; }
            if (MayGo(() => Left?.Invoke())) Left?.Invoke();
        }

        public bool MayGo(Action then)
        {
            EndType(true);
            if (st.Busy || !st.Dirty) return true;
            StopPlaying();
            DialogResult say;
            if (LookEdit.AnswerForTest != null) say = LookEdit.AnswerForTest();
            else using (var d = new LookEdit.LookLeave(s, "Save them as a new file, or leave without them. The original stays as it is either way.")) say = d.ShowDialog(FindForm());
            if (say == DialogResult.No) return true;
            if (say == DialogResult.OK) Save(then);
            return false;
        }

        // ------------------------------------------------------------ saving
        void Tell(string text) { st.Said = text; Changed(); }

        public void Save(Action then, bool replace = false)
        {
            if (!Can || st.Busy) return;
            EndType(true); StopPlaying();
            st.Cropping = false;
            var state = st; var plan = st.Plan.Copy(); var info = st.Info; var host = req.Host; string source = st.Path;
            if (plan.Format == ClipFormat.Small && plan.TooLongForSmall()) { Tell("Too long to fit under 10 MB. Keep a shorter part."); return; }
            string exe = EnginePacks.Find(Eng.Ffmpeg);
            if (exe == null) { st.Missing = true; st.Info = null; Changed(); return; }
            string ext = plan.Format == ClipFormat.Gif ? ".gif" : ".mp4";
            string dir = Path.GetDirectoryName(source), name = ClipPlan.Name(source);
            if (!LookEdit.CanWrite(dir))
            {
                replace = false;
                string to;
                if (LookEdit.AskForTest != null) to = LookEdit.AskForTest(name + ext);
                else using (var d = new SaveFileDialog { Title = "Save the edited video", FileName = name + ext, DefaultExt = ext.Substring(1), OverwritePrompt = false, Filter = ext == ".gif" ? "GIF (*.gif)|*.gif" : "MP4 video (*.mp4)|*.mp4", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) })
                        to = d.ShowDialog(FindForm()) == DialogResult.OK ? d.FileName : null;
                if (string.IsNullOrEmpty(to)) return;
                dir = Path.GetDirectoryName(to); name = Path.GetFileNameWithoutExtension(to);
            }
            var job = new ConvertJob { Src = source, Target = ext.Substring(1), Tool = "Edit", Status = "Waiting" };
            string made = null; OpResult journal = null;
            job.Work = (progress, ct) =>
            {
                made = ClipSave.Make(exe, plan, info, source, dir, name, ext, (f, say) =>
                {
                    progress(f, say);
                    state.View?.Progressed(f);
                }, ct);
                journal = replace ? host.Replaced(made, source) : host.Made(made);
                made = journal.Paths.LastOrDefault() ?? made;
                return made;
            };
            job.Ended = () =>
            {
                state.Busy = false; state.Job = null; state.Progress = 0;
                if (made == null || journal == null || !journal.Ok)
                {
                    host.CancelEdit(job);   // its row on Convert: the editor says what happened
                    state.Said = job.Error ?? (made != null ? journal?.Errors.FirstOrDefault() : null) ?? "Stopped. Nothing was saved.";
                    state.View?.Changed();
                    return;
                }
                state.First = plan.Copy();
                if (state.Gone) return;
                state.View?.Changed();
                if (then != null) then(); else host.Kept(made, journal.Batch, replace && !journal.KeptBoth);
            };
            st.Busy = true; st.Job = job; st.Progress = 0; st.Said = null;
            Changed();
            host.QueueEdit(job);
        }

        // from the converter's thread
        void Progressed(double f)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { if (!st.Busy) return; st.Progress = f; Invalidate(); }));
            }
            catch (InvalidOperationException hid) { Log.Hidden(hid); }
        }

        public void CancelSave()
        {
            var j = st.Job;
            if (j == null) return;
            if (req.Host.CancelEdit(j)) j.End();   // still waiting behind another conversion
            else try { j.Cts?.Cancel(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        void GetFfmpeg()
        {
            if (st.Getting) return;
            var state = st;
            st.Getting = true; Changed();
            req.Host.GetFfmpeg(ok =>
            {
                state.Getting = false;
                if (state.Gone) return;
                if (ok) state.Load();
                state.View?.Changed();
            });
        }

        // ------------------------------------------------------------ tests
        public Rectangle[] LayoutForTest => Controls.Cast<Control>().Where(c => c.Visible).Select(c => c.Bounds).ToArray();
        public Rectangle StripForTest => strip;
    }
}
