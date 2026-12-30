using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // What's new: whatsnew/pages.txt built into the exe, shown once after an update and from Settings > Updates.
    static class WhatsNew
    {
        public sealed class Page
        {
            public Version Version;
            public string Title = "", Go = "", Gif = "";
            public readonly List<string> Text = new List<string>(), Items = new List<string>();
        }

        public const int Most = 3;

        public static List<Page> Parse(string text)
        {
            var all = new List<Page>(); Page p = null;
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    p = Version.TryParse(line.Trim('[', ']'), out var v) ? new Page { Version = v } : null;
                    if (p != null) all.Add(p);
                    continue;
                }
                int eq = line.IndexOf('=');
                if (p == null || eq <= 0) continue;
                string k = line.Substring(0, eq), val = line.Substring(eq + 1).Trim();
                if (k == "title") p.Title = val;
                else if (k == "text") p.Text.Add(val);
                else if (k == "item") p.Items.Add(val);
                else if (k == "go") p.Go = val;
                else if (k == "gif") p.Gif = val;
            }
            return all;
        }

        public static List<Page> All
        {
            get
            {
                using (var s = typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew.pages.txt"))
                    if (s != null) using (var r = new StreamReader(s, Encoding.UTF8)) return Parse(r.ReadToEnd());
                return new List<Page>();
            }
        }

        // the newest pages up to this version (skipped versions give only the newest)
        public static List<Page> Newest(List<Page> all, string current)
        {
            if (!Version.TryParse(current, out var now)) return new List<Page>();
            var upTo = all.Where(p => p.Version <= now).ToList();
            if (upTo.Count == 0) return upTo;
            var top = upTo.Max(p => p.Version);
            return upTo.Where(p => p.Version == top).Take(Most).ToList();
        }

        // what to show by itself: nothing once these have been seen
        public static List<Page> Unseen(List<Page> all, string current, string seen)
        {
            var newest = Newest(all, current);
            return newest.Count > 0 && Version.TryParse(seen, out var had) && had >= newest[0].Version ? new List<Page>() : newest;
        }

        public static string Heading(Version v) => "What's new in " + v.ToString(v.Build > 0 ? 3 : 2);
    }

    class WhatsNewWindow : DarkDialog
    {
        const int Inner = 412, Pictured = 280;
        readonly List<WhatsNew.Page> pages;
        readonly NewsBody body;
        readonly FlatBtn tryIt, next;
        int at;
        public string Go { get; private set; }          // where Try it was pressed to
        public int AtForTest => at;
        public void StepForTest(int by) => Step(by);

        public WhatsNewWindow(List<WhatsNew.Page> pages, float s) : base(WhatsNew.Heading(pages[0].Version), s, 58 + Pictured + 100 + 54)
        {
            this.pages = pages;
            foreach (var title in Controls.OfType<SLabel>()) title.Left -= S(3);   // the label's own padding: the words stand on the left line
            int rightLine = S(24) + S(Inner);
            var shut = new FlatBtn("\u00D7", s) { Size = new Size(S(32), S(32)), AccessibleName = "Close" };
            shut.Location = new Point(rightLine - shut.Width + shut.Inset + 1, S(16));
            shut.Click += (o, e) => Close();
            Controls.Add(shut);
            body = new NewsBody(s) { Location = new Point(S(24), S(58)), Size = new Size(S(Inner), S(Pictured + 100)), BackColor = Theme.Bg };
            Controls.Add(body);
            int y = S(58 + Pictured + 100 + 6);
            next = new FlatBtn("Done", s, true) { Width = S(116) };
            next.Location = new Point(rightLine - next.Width + next.Inset + 1, y);
            next.Click += (o, e) => { if (at < this.pages.Count - 1) Step(1); else Close(); };
            tryIt = new FlatBtn("Try it", s) { Location = new Point(next.Left - S(8) - S(100), y), Width = S(100) };
            tryIt.Click += (o, e) => { Go = this.pages[at].Go; Close(); };
            body.Dots = pages.Count;
            body.Picked += i => Step(i - at);
            Controls.Add(tryIt); Controls.Add(next);
            ShowPageAt(0);
        }

        void Step(int by)
        {
            int to = Math.Max(0, Math.Min(pages.Count - 1, at + by));
            if (to != at) ShowPageAt(to);
        }

        void ShowPageAt(int i)
        {
            at = i;
            var p = pages[i];
            body.Show(p, i);
            next.Text = i < pages.Count - 1 ? "Next" : "Done";
            tryIt.Visible = p.Go.Length > 0;
            next.Invalidate(); tryIt.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Left) { Step(-1); return true; }
            if (keyData == Keys.Right) { Step(1); return true; }
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == Keys.Enter) { next.PerformClickForTest(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // the moving picture, the title, the words and the dots. Its timer runs only while there is a moving picture on screen
        sealed class NewsBody : Control, IGlassy
        {
            readonly float s;
            int S(float v) => (int)Math.Round(v * s);
            readonly Font fTitle, fText;
            readonly Timer tick = new Timer();
            readonly LookTex tex = new LookTex();
            WhatsNew.Page page;
            int index;
            public int Dots;
            public event Action<int> Picked;
            Image gif; MemoryStream gifData; int frame, frames; int[] delays; Bitmap shown; bool sent;

            public NewsBody(float scale)
            {
                s = scale;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                fTitle = Theme.UiSemi(11.5f); fText = Theme.Body(9.5f);
                tick.Tick += (o, e) => { if (gif == null || !Visible) { tick.Stop(); return; } Frame((frame + 1) % frames); };
            }

            public void Show(WhatsNew.Page p, int i)
            {
                page = p; index = i;
                Drop();
                if (p.Gif.Length > 0)
                {
                    try
                    {
                        using (var res = typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew." + p.Gif))
                            if (res != null)
                            {
                                gifData = new MemoryStream(); res.CopyTo(gifData); gifData.Position = 0;
                                gif = Image.FromStream(gifData);
                                frames = gif.GetFrameCount(FrameDimension.Time);
                                byte[] d = null; try { d = gif.GetPropertyItem(0x5100).Value; } catch (ArgumentException) { }   // a GIF of one picture may not say how long
                                delays = Enumerable.Range(0, frames).Select(n => d == null || d.Length < n * 4 + 4 ? 100 : Math.Max(20, BitConverter.ToInt32(d, n * 4) * 10)).ToArray();
                                shown = new Bitmap(Width, PictureBox.Height, PixelFormat.Format32bppPArgb);
                                Frame(0);
                                if (frames > 1) tick.Start();
                            }
                    }
                    catch (Exception hid) { Log.Hidden(hid); Drop(); }
                }
                Invalidate();
            }

            Rectangle PictureBox => new Rectangle(0, 0, Width, S(Pictured));

            void Frame(int n)
            {
                frame = n;
                gif.SelectActiveFrame(FrameDimension.Time, n);
                using (var g = Graphics.FromImage(shown))
                {
                    g.Clear(Color.Transparent);
                    float k = Math.Min(shown.Width / (float)gif.Width, shown.Height / (float)gif.Height), w = gif.Width * k, h = gif.Height * k;
                    var to = new RectangleF((shown.Width - w) / 2, (shown.Height - h) / 2, w, h);
                    g.InterpolationMode = InterpolationMode.Bilinear; g.PixelOffsetMode = PixelOffsetMode.Half; g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var round = Kit.Round(to, S(12))) { g.SetClip(round); g.DrawImage(gif, to); }
                }
                tick.Interval = delays[n];
                sent = false;
                Invalidate();
            }

            void Drop()
            {
                tick.Stop();
                gif?.Dispose(); gifData?.Dispose(); shown?.Dispose(); gif = null; gifData = null; shown = null;
            }

            Rectangle DotAt(int i) => new Rectangle(i * S(16), Height - S(12), S(8), S(8));

            // the words under the picture; a page of fixes has its list where the picture would be
            void Words(Action<RectangleF, float, Color> fill, Action<string, Font, Rectangle, Color, TextFormatFlags> text)
            {
                const TextFormatFlags wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                const TextFormatFlags line = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                if (page == null) return;
                int y;
                if (page.Items.Count > 0)
                {
                    text(page.Title, fTitle, new Rectangle(0, S(4), Width, S(28)), Theme.Text, line);
                    y = S(44);
                    foreach (var item in page.Items)
                    {
                        fill(new RectangleF(0, y + S(7), S(6), S(6)), S(3), Theme.Accent);
                        text(item, fText, new Rectangle(S(20), y, Width - S(20), S(44)), Theme.Text, wrap);
                        y += S(46);
                    }
                }
                else
                {
                    y = gif != null ? PictureBox.Bottom + S(10) : S(4);
                    text(page.Title, fTitle, new Rectangle(0, y, Width, S(26)), Theme.Text, line);
                    y += S(30);
                    text(string.Join(" ", page.Text), fText, new Rectangle(0, y, Width, S(44)), Theme.Sub, wrap);
                }
                if (Dots > 1)
                    for (int i = 0; i < Dots; i++) fill(DotAt(i), S(4), i == index ? Theme.Text : Color.FromArgb(70, 255, 255, 255));
            }

            void IGlassy.Compose(GlassPen p)
            {
                if (shown != null)
                {
                    if (!sent) { tex.Anew(); sent = true; }
                    p.Whole(tex.Take(p, shown), PictureBox);
                }
                Words((r, rad, c) => p.Fill(r, rad, c), (t, f, r, c, how) => p.Text(t, f, r, c, how));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                // hidden with its window (Win+D) stops the timer; being painted again means it is back on screen
                if (gif != null && frames > 1 && !tick.Enabled) tick.Start();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                if (shown != null) g.DrawImageUnscaled(shown, 0, 0);
                Words((r, rad, c) => Kit.Fill(g, r, rad, c), (t, f, r, c, how) => Ux.Text(g, t, f, r, c, how));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                for (int i = 0; i < Dots; i++) if (Rectangle.Inflate(DotAt(i), S(5), S(6)).Contains(e.Location)) Picked?.Invoke(i);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { Drop(); tick.Dispose(); tex.Dispose(); fTitle.Dispose(); fText.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }
}
