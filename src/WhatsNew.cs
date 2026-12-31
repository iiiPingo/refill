using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
            public string Title = "", Go = "", Clip = "";
            public readonly List<string> Text = new List<string>(), Items = new List<string>();
        }

        public const int Most = 10;

        public static string ClipsForTest;   // tests: clips and stills from a folder instead of the ones built in

        internal static Stream Media(string name)
        {
            if (ClipsForTest == null) return typeof(WhatsNew).Assembly.GetManifestResourceStream("whatsnew." + name);
            string f = Path.Combine(ClipsForTest, name);
            return File.Exists(f) ? File.OpenRead(f) : null;
        }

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
                else if (k == "clip") p.Clip = val;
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
        public bool ClipPlayingForTest => body.Playing;
        public int ClipLoopsForTest => body.Loops;
        public bool StillForTest => body.HasStill;
        protected override bool Anchored => true;       // a video keeps a real window of its own, which a floating glass sheet can't show
        Form under;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            under = Owner;
            if (under != null) under.Resize += OwnerResized;
        }
        void OwnerResized(object o, EventArgs e) => body.Rest(under.WindowState == FormWindowState.Minimized);   // nothing plays unseen
        protected override void Dispose(bool disposing)
        {
            if (disposing && under != null) { under.Resize -= OwnerResized; under = null; }
            base.Dispose(disposing);
        }
        public int AtForTest => at;
        public int ListEndForTest => body.ListEndForTest;     // against the dots
        public int ListRoomForTest => body.Height - S(18);
        public void StepForTest(int by) => Step(by);
        public float DotForTest => body.DotForTest; public bool DotMovesForTest => body.DotMovesForTest; public RectangleF DotRectForTest => body.DotRectForTest;

        public WhatsNewWindow(List<WhatsNew.Page> pages, float s) : base(WhatsNew.Heading(pages[0].Version), s, 58 + Pictured + 100 + 54)
        {
            this.pages = pages;
            // the label's own padding: the words stand on the left line. A set width: the glass draws its letters a little
            // wider than Windows measures them, and an auto sized label then lost the version number
            foreach (var title in Controls.OfType<SLabel>()) { int h = title.PreferredHeight; title.AutoSize = false; title.SetBounds(title.Left - S(3), title.Top, S(340), h); }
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

        // the clip, the title, the words and the dots. The clip plays only while its window is there to be seen
        sealed class NewsBody : Control, IGlassy
        {
            readonly float s;
            int S(float v) => (int)Math.Round(v * s);
            readonly Font fTitle, fText;
            readonly LookTex tex = new LookTex();
            WhatsNew.Page page;
            int index;
            public int Dots;
            public event Action<int> Picked;
            Bitmap still; bool sent;
            NewsClip clip;

            public bool Playing => clip != null && clip.Playing;
            public int Loops => clip?.Loops ?? 0;
            public bool HasStill => still != null;

            public NewsBody(float scale)
            {
                s = scale;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                fTitle = Theme.UiSemi(11.5f); fText = Theme.Body(9.5f);
                Action dots = () => { if (!IsDisposed && IsHandleCreated) Invalidate(new Rectangle(0, Height - S(18), Width, S(18))); };
                front = new Tween(0, dots); back = new Tween(0, dots);
                wait = new Timer { Interval = GlideMs + 40 };
                wait.Tick += (o, e) => { wait.Stop(); Play(); };
            }

            // The white dot is two ends that both go to the new place, the one in front quicker, so it stretches on the way.
            // Each starts from where it is, so quick clicks carry on instead of starting over
            const int GlideMs = 200;
            readonly Tween front, back;
            readonly Timer wait;   // the clip is opened once the dot has arrived: opening one holds the window for a moment
            public float DotForTest => (float)(front.Value + back.Value) / 2;
            public bool DotMovesForTest => front.Running || back.Running;
            public RectangleF DotRectForTest => DotNow;
            RectangleF DotNow
            {
                get
                {
                    float a = (float)Math.Min(front.Value, back.Value) * S(16), b = (float)Math.Max(front.Value, back.Value) * S(16);
                    return new RectangleF(a, Height - S(12), b - a + S(8), S(8));
                }
            }

            public void Show(WhatsNew.Page p, int i)
            {
                bool first = page == null;
                page = p; index = i;
                if (first) { front.Snap(i); back.Snap(i); }
                else { front.To(i, GlideMs * .6 / Kit.Scale, Ease.OutCubic); back.To(i, GlideMs / Kit.Scale, Ease.InOutCubic); }
                wait.Stop();
                Drop();
                if (p.Clip.Length > 0)
                {
                    try
                    {
                        using (var res = WhatsNew.Media(System.IO.Path.ChangeExtension(p.Clip, ".jpg")))
                            if (res != null)
                                using (var read = Image.FromStream(res))
                                {
                                    still = new Bitmap(Width, S(Pictured), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                                    using (var g = Graphics.FromImage(still)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(read, PictureBox); }
                                    sent = false;
                                }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                    if (first || !Anim.Enabled) Play(); else wait.Start();
                }
                Invalidate();
            }
            void Play()
            {
                if (IsDisposed || page == null || page.Clip.Length == 0 || clip != null) return;
                try
                {
                    using (var res = WhatsNew.Media(page.Clip))
                        if (res != null) clip = new NewsClip(res, page.Clip, this, PictureBox, Invalidate);
                    if (resting) clip?.Rest(true);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            bool resting;
            public void Rest(bool rest) { resting = rest; clip?.Rest(rest); }

            Rectangle PictureBox => new Rectangle(0, 0, Width, S(Pictured));

            void Drop()
            {
                clip?.Dispose(); clip = null;
                still?.Dispose(); still = null;
            }

            Rectangle DotAt(int i) => new Rectangle(i * S(16), Height - S(12), S(8), S(8));

            // as high as its own lines, so the gaps between items are even. A little narrower: the glass draws letters wider than Windows measures
            int ItemHigh(string item) => TextRenderer.MeasureText(item, fText, new Size((Width - S(20)) * 24 / 25, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            internal int ListEndForTest => page == null ? 0 : S(44) + page.Items.Sum(i => ItemHigh(i) + S(12));

            // the words under the picture; a page of fixes has its list where the picture would be
            void Words(Action<RectangleF, float, Color> fill, Action<string, Font, Rectangle, Color, TextFormatFlags> text)
            {
                const TextFormatFlags wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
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
                        y += ItemHigh(item) + S(12);
                    }
                }
                else
                {
                    y = still != null || clip != null && !clip.Failed ? PictureBox.Bottom + S(8) : S(4);
                    text(page.Title, fTitle, new Rectangle(0, y, Width, S(26)), Theme.Text, line);
                    y += S(28);
                    text(string.Join(" ", page.Text), fText, new Rectangle(0, y, Width, S(46)), Theme.Sub, wrap);
                }
                if (Dots > 1)
                    {
                    for (int i = 0; i < Dots; i++) fill(DotAt(i), S(4), Color.FromArgb(70, 255, 255, 255));
                    fill(DotNow, S(4), Theme.Text);
                }
            }

            void IGlassy.Compose(GlassPen p)
            {
                if (still != null)
                {
                    if (!sent) { tex.Anew(); sent = true; }
                    p.Whole(tex.Take(p, still), PictureBox);
                }
                Words((r, rad, c) => p.Fill(r, rad, c), (t, f, r, c, how) => p.Text(t, f, r, c, how));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                if (still != null) g.DrawImageUnscaled(still, 0, 0);
                Words((r, rad, c) => Kit.Fill(g, r, rad, c), (t, f, r, c, how) => Ux.Text(g, t, f, r, c, how));
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                for (int i = 0; i < Dots; i++) if (Rectangle.Inflate(DotAt(i), S(5), S(6)).Contains(e.Location)) Picked?.Invoke(i);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { wait.Dispose(); front.Snap(index); back.Snap(index); Drop(); tex.Dispose(); fTitle.Dispose(); fText.Dispose(); }
                base.Dispose(disposing);
            }
        }

        // one clip through the same Windows player as the Gallery's: no sound, round and round. Windows plays from a file,
        // so the built in clip is written to the temp folder while it shows
        sealed class NewsClip : IDisposable
        {
            const int EV_PLAY = 0, EV_ITEM_CREATED = 5, EV_ITEM_SET = 6, EV_ERROR = 10, EV_ENDED = 11;
            readonly VideoSurface surface = new VideoSurface { BackColor = Color.Black };
            readonly Action changed;
            readonly string file;
            IMFPMediaPlayer mp;
            MfpCallback cb;
            bool started, resting;
            public bool Playing { get; private set; }
            public bool Failed { get; private set; }
            public int Loops { get; private set; }

            public NewsClip(Stream from, string name, Control host, Rectangle at, Action changed)
            {
                this.changed = changed;
                file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Refill-news-" + System.Diagnostics.Process.GetCurrentProcess().Id + "-" + System.IO.Path.GetFileName(name));
                try
                {
                    using (var to = File.Create(file)) from.CopyTo(to);
                    // shown only once the clip plays: until then the still (or the plain page) stays
                    surface.Bounds = at; surface.Visible = false;
                    surface.HasVideo = () => mp != null && Playing;
                    surface.PaintVideo = () => { if (mp != null && Playing) try { mp.UpdateVideo(); } catch (Exception hid) { Log.Hidden(hid); } };
                    host.Controls.Add(surface);
                    var made = surface.Handle;
                    started = MfStartup(0x20070, 0) >= 0;
                    cb = new MfpCallback { Event = OnEvent };
                    if (MFPCreateMediaPlayer(file, 0, 0, cb, surface.Handle, out mp) < 0 || mp == null) Fail();
                }
                catch (Exception ex) { Log.Hidden(ex); Fail(); }
            }

            void OnEvent(int type, int hr)
            {
                if (mp == null) return;
                if (type == EV_ERROR || hr < 0 && (type == EV_ITEM_CREATED || type == EV_ITEM_SET || type == EV_PLAY)) { Fail(); return; }
                if (type == EV_ITEM_SET)
                {
                    mp.SetMute(1);
                    var size = new NativeSize(); var shape = new NativeSize();
                    if (mp.GetNativeVideoSize(ref size, ref shape) < 0 || size.cx <= 0) { Fail(); return; }
                    mp.SetBorderColor(0);
                    if (!resting) mp.Play();
                }
                else if (type == EV_PLAY && !Playing) { Playing = true; surface.Visible = true; surface.Invalidate(); changed(); }
                else if (type == EV_ENDED)
                {
                    Loops++;
                    var kind = Guid.Empty; var at = new PropVariant { vt = 20, hVal = 0 };   // VT_I8: back to the start
                    mp.SetPosition(ref kind, ref at);
                    if (!resting) mp.Play();
                }
            }

            public void Rest(bool rest)
            {
                if (rest == resting || mp == null) return;
                resting = rest;
                try { if (rest) mp.Pause(); else mp.Play(); } catch (Exception hid) { Log.Hidden(hid); }
            }

            void Fail() { Failed = true; Playing = false; Shut(); surface.Visible = false; changed(); }

            void Shut()
            {
                var m = mp; mp = null;
                if (cb != null) { cb.Event = null; cb = null; }
                if (m == null) return;
                try { m.Shutdown(); } catch (Exception hid) { Log.Hidden(hid); }
                try { Marshal.FinalReleaseComObject(m); } catch (Exception hid) { Log.Hidden(hid); }
            }

            public void Dispose()
            {
                Shut();
                if (started) { try { MFShutdown(); } catch (Exception hid) { Log.Hidden(hid); } started = false; }
                surface.Dispose();
                try { File.Delete(file); } catch (Exception hid) { Log.Hidden(hid); }
            }

            [DllImport("mfplay.dll")]
            static extern int MFPCreateMediaPlayer([MarshalAs(UnmanagedType.LPWStr)] string url, int startPlayback, int options, IMFPMediaPlayerCallback callback, IntPtr hwnd, out IMFPMediaPlayer player);
            [DllImport("mfplat.dll", EntryPoint = "MFStartup")]
            static extern int MfStartup(int version, int flags);
            [DllImport("mfplat.dll")]
            static extern int MFShutdown();
        }
    }
}
