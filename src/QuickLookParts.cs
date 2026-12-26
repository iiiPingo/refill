using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // one file on the quick look pane. Everything about the file is read off the window's thread and kept in memory.
    interface ILook
    {
        void Begin();                  // laid out: it knows its size now
        void Wheel(int delta);
        void Key(Keys k);
        event Action<string> Failed;   // can't show it, and why
    }

    // a full-size picture on the graphics card, sent there once
    sealed class LookTex : IDisposable
    {
        GlassTex t; GlassGpu on; Bitmap of;
        public GlassTex Take(GlassPen p, Bitmap b)
        {
            var gpu = GlassUi.Gpu;
            if (t != null && (on != gpu || t.W != b.Width || t.H != b.Height)) Dispose();
            if (t == null) { t = gpu.Make(b.Width, b.Height, false); on = gpu; }
            if (of != b) { gpu.Upload(t, Point.Empty, b); of = b; p.Host.Fresh(); }
            return t;
        }
        public void Anew() => of = null;   // the same bitmap, drawn on again
        public void Dispose() { t?.Dispose(); t = null; of = null; }
    }

    static class LookIo
    {
        static readonly bool Mono = Type.GetType("Mono.Runtime") != null;
        const long MostPicture = 600L << 20, MostGif = 80L << 20;
        public const int Patience = 10000;   // ms before a file that won't open gives way to a card saying so
        // no more than three pictures are worked out at once, however fast the arrows go
        public static readonly SemaphoreSlim Gate = new SemaphoreSlim(3);

        public static bool Moves(string path) => Formats.Ext(path) == "gif" && new FileInfo(path).Length < MostGif;

        // the picture at the size it is shown at (Windows' own reader, the one the Gallery's previews use), and its full size
        public static Bitmap Picture(string path, Size box, out Size full)
        {
            full = Size.Empty;
            if (!File.Exists(path)) throw new IOException("It isn't there any more.");
            if (new FileInfo(path).Length > MostPicture) throw new IOException("This picture is too big to preview.");
            Bitmap b = null;
            if (!Mono) b = ImageProbe.Fit(path, box.Width, box.Height, out full);
            if (b != null) return b;
            try { using (var img = ImageIo.Load(path)) { full = img.Size; return Sized(img, box); } }
            catch (Exception hid) { Log.Hidden(hid); }
            if (!Mono) b = VideoProbe.Thumb(path, Math.Min(1600, Math.Max(box.Width, box.Height)));   // a design file: Windows may have a preview of it
            if (b == null) throw new IOException("Couldn't open this picture.");
            return b;
        }

        public static Bitmap Sized(Image img, Size box)
        {
            double k = Math.Min(1, Math.Min(box.Width / (double)img.Width, box.Height / (double)img.Height));
            var b = new Bitmap(Math.Max(1, (int)Math.Round(img.Width * k)), Math.Max(1, (int)Math.Round(img.Height * k)), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, b.Width, b.Height), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
            }
            return b;
        }
    }

    // a picture, fitted; a GIF keeps moving
    sealed class LookPicture : Control, IGlassy, ILook
    {
        readonly float s;
        readonly string path;
        readonly CancellationToken stop;
        CancellationTokenSource mine;
        readonly Stopwatch since;
        readonly LookTex tex = new LookTex();
        readonly System.Windows.Forms.Timer again = new System.Windows.Forms.Timer { Interval = 180 };
        Bitmap now; bool small, begun;
        Size asked;
        int due;       // 1 while a frame waits to be taken: the GIF never gets ahead of the window
        public Size Full { get; private set; }
        public event Action<string> Failed;
        public event Action Known;
        // for tests: when the first picture, and the sharp one, were on screen, in ms after quick look was opened
        public double FirstMs = -1, SharpMs = -1;
        public int FramesForTest;
        public int Frame { get; private set; }   // of a GIF: the one on screen
        public bool HasPicture => now != null;

        public LookPicture(float scale, string path, Bitmap thumb, Stopwatch since, CancellationToken stop)
        {
            s = scale; this.path = path; this.stop = stop; this.since = since;
            now = thumb; small = thumb != null;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Enabled = false;   // the mouse goes to the pane
            again.Tick += (o, e) => { again.Stop(); Load(); };
        }

        public void Begin() { begun = true; Load(); }
        public void Wheel(int delta) { }
        public void Key(Keys k) { }

        // a window made bigger wants a sharper one
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!begun || asked.IsEmpty || Width <= asked.Width * 1.05 && Height <= asked.Height * 1.05) return;
            again.Stop(); again.Start();
        }

        void Load()
        {
            var box = asked = new Size(Math.Max(1, Width), Math.Max(1, Height));
            mine?.Cancel();
            mine = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var ct = mine.Token;
            var ui = UiTasks.Here;
            void Ui(Action a) => Task.Factory.StartNew(a, CancellationToken.None, TaskCreationOptions.None, ui);
            Task.Delay(LookIo.Patience, ct).ContinueWith(t => { if (!t.IsCanceled && !IsDisposed && now == null) Failed?.Invoke("This picture takes too long to open."); }, ui);
            Task.Run(() =>
            {
                LookIo.Gate.Wait(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();   // already walked past
                    var b = LookIo.Picture(path, box, out var full);
                    Ui(() => Take(b, full, ct));
                }
                finally { LookIo.Gate.Release(); }
                if (LookIo.Moves(path)) Play(box, ct, Ui);
            }).ContinueWith(t =>
            {
                if (IsDisposed || ct.IsCancellationRequested || !t.IsFaulted) return;
                var why = t.Exception.GetBaseException();
                if (now != null && !small) { Log.Hidden(why); return; }   // a GIF whose later frames are broken keeps its first
                Failed?.Invoke(why is IOException && why.Message.Length < 60 ? why.Message : "Couldn't open this picture.");
            }, ui);
        }

        void Take(Bitmap b, Size full, CancellationToken ct, int frame = 0)
        {
            if (IsDisposed || ct.IsCancellationRequested) { b.Dispose(); return; }
            var old = now;
            now = b; small = false; FramesForTest++; Frame = frame;
            old?.Dispose();
            if (!full.IsEmpty && full != Full) { Full = full; Known?.Invoke(); }
            Invalidate();
        }

        // a GIF's frames, each worked out just before it is due; only the shown one is kept
        void Play(Size box, CancellationToken ct, Action<Action> ui)
        {
            using (var ms = new MemoryStream(File.ReadAllBytes(path)))
            using (var img = Image.FromStream(ms))
            {
                int n = 1;
                try { n = img.GetFrameCount(FrameDimension.Time); } catch (Exception hid) { Log.Hidden(hid); }
                if (n < 2) return;
                byte[] waits = null;
                try { waits = img.GetPropertyItem(0x5100)?.Value; } catch (Exception hid) { Log.Hidden(hid); }
                var full = img.Size;
                var clock = Stopwatch.StartNew();
                double at = 0;
                for (int i = 1; !ct.IsCancellationRequested; i = (i + 1) % n)
                {
                    int was = (i + n - 1) % n, wait = waits != null && waits.Length >= was * 4 + 4 ? BitConverter.ToInt32(waits, was * 4) * 10 : 100;
                    at += wait < 20 ? 100 : wait;   // as browsers do with a GIF that gives no time
                    img.SelectActiveFrame(FrameDimension.Time, i);
                    var b = LookIo.Sized(img, box);
                    double left = at - clock.Elapsed.TotalMilliseconds;
                    if (left < -500) at -= left;   // too heavy for its own pace: slower, never a rush to catch up
                    if (left > 0 && ct.WaitHandle.WaitOne((int)left)) { b.Dispose(); return; }
                    while (Volatile.Read(ref due) != 0) if (ct.WaitHandle.WaitOne(15)) { b.Dispose(); return; }   // not drawn yet (a hidden window): it waits
                    Volatile.Write(ref due, 1);
                    int shown = i;
                    ui(() => Take(b, full, ct, shown));
                }
            }
        }

        RectangleF Place()
        {
            float w = now.Width, h = now.Height;
            if (!Full.IsEmpty) { w = Full.Width; h = Full.Height; }
            else if (small && Math.Max(w, h) >= S(90)) { w *= 100; h *= 100; }   // the small preview of a picture whose own size isn't known yet: assume a big one
            float k = Math.Min(Math.Min(Width / w, Height / h), Math.Max(1, Math.Min(3, 300 * s / Math.Max(w, h))));   // tiny ones up to three times
            w *= k; h *= k;
            return new RectangleF((float)Math.Round((Width - w) / 2), (float)Math.Round((Height - h) / 2), (float)Math.Round(w), (float)Math.Round(h));
        }
        int S(float v) => (int)Math.Round(v * s);

        void Seen()
        {
            Volatile.Write(ref due, 0);
            if (FirstMs < 0) FirstMs = since.Elapsed.TotalMilliseconds;
            if (SharpMs < 0 && !small) SharpMs = since.Elapsed.TotalMilliseconds;
        }

        // what it was made from: shown in the same frame while the button is held on it
        public string MadeFrom;
        Bitmap before; readonly LookTex oldTex = new LookTex(); bool peek, asking;
        public bool PeekingForTest => peek && before != null;
        public bool Over(Point inMe) => now != null && Place().Contains(inMe);
        public void Peek(bool on)
        {
            if (on == peek) return;
            peek = on;
            if (on && before == null && !asking && MadeFrom != null)
            {
                asking = true;
                var box = new Size(Math.Max(1, Width), Math.Max(1, Height)); string from = MadeFrom;
                Task.Run(() => { try { return LookIo.Picture(from, box, out _); } catch (Exception hid) { Log.Hidden(hid); return null; } })
                    .ContinueWith(t =>
                    {
                        asking = false;
                        if (IsDisposed) { t.Result?.Dispose(); return; }
                        before = t.Result;
                        if (before == null) Failed?.Invoke("The original isn't there any more.");
                        Invalidate();
                    }, UiTasks.Here);
            }
            Invalidate();
        }

        // the small "Original" label: at the top of the picture it names
        internal static RectangleF TagOn(RectangleF picture, Font f, float s, PointF origin)
        {
            var z = TextRenderer.MeasureText("Original", f, Size.Empty, TextFormatFlags.NoPrefix);
            float w = z.Width + 16 * s, h = z.Height + 6 * s;
            return new RectangleF(origin.X + picture.X + (picture.Width - w) / 2, origin.Y + picture.Y + 8 * s, w, h);
        }
        internal static void Tag(GlassPen p, RectangleF r, Font f)
        {
            p.Fill(r, r.Height / 2, Color.FromArgb(238, 22, 22, 24));
            p.Text("Original", f, r, Color.White, Ux.C);
        }
        internal static void Tag(Graphics g, RectangleF r, Font f)
        {
            Kit.Fill(g, r, r.Height / 2, Color.FromArgb(238, 22, 22, 24));
            Ux.Text(g, "Original", f, Rectangle.Round(r), Color.White, Ux.C);
        }
        Font tagFont;
        Font TagFont => tagFont ?? (tagFont = Theme.Body(9f));

        void IGlassy.Compose(GlassPen p)
        {
            if (Width < 2 || Height < 2) return;
            if (now == null) { float w = Math.Min(Width, Height * 1.5f); p.Loading(new RectangleF((Width - w) / 2, 0, w, Height), S(12), .05f); return; }
            var at = Place();
            if (PeekingForTest) { p.Whole(oldTex.Take(p, before), at, S(10)); Tag(p, TagOn(at, TagFont, s, PointF.Empty), TagFont); }
            else p.Whole(tex.Take(p, now), at, S(10));
            Seen();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (now == null) return;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(PeekingForTest ? before : now, Place());
            if (PeekingForTest) Tag(g, TagOn(Place(), TagFont, s, PointF.Empty), TagFont);
            Seen();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { mine?.Cancel(); again.Dispose(); tex.Dispose(); now?.Dispose(); now = null; oldTex.Dispose(); before?.Dispose(); before = null; tagFont?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // words that scroll: the start of a text file, or what an archive holds
    sealed class LookText : Control, IGlassy, ILook
    {
        readonly float s;
        readonly Func<string> read;
        readonly bool code;
        readonly CancellationToken stop;
        readonly Font font;
        readonly SmoothScroller sc;
        string[] source = { "Loading…" };
        List<string> lines = new List<string>();
        int wrappedAt = -1;
        public event Action<string> Failed;
        public IReadOnlyList<string> LinesForTest => lines;
        int S(float v) => (int)Math.Round(v * s);
        int Lh => (int)Math.Ceiling(font.GetHeight(96) * 1.12f);
        int Tall => lines.Count * Lh + 2 * S(14);

        public LookText(float scale, Func<string> read, bool code, CancellationToken stop)
        {
            s = scale; this.read = read; this.code = code; this.stop = stop;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            font = code ? new Font("Consolas", 10f * s * 96 / 72, GraphicsUnit.Pixel) : Theme.Body(10f);
            sc = new SmoothScroller(this, () => Tall - Height) { S = S };
        }

        public void Begin()
        {
            var ui = UiTasks.Here;
            Task.Run(read).ContinueWith(t =>
            {
                if (stop.IsCancellationRequested || IsDisposed) return;
                if (t.IsFaulted) { Failed?.Invoke("Couldn't read this file."); return; }
                source = t.Result.Replace("\r\n", "\n").Replace("\t", "    ").Split('\n');
                wrappedAt = -1; Wrap(); sc.JumpTo(0); Invalidate();
            }, ui);
        }

        // long lines go on under themselves
        void Wrap()
        {
            int w = Math.Max(S(60), Math.Min(1900, Width - 2 * S(18)));
            if (w == wrappedAt) return;
            wrappedAt = w;
            float one = TextRenderer.MeasureText(new string('n', 40), font, Size.Empty, Ux.L & ~TextFormatFlags.EndEllipsis).Width / 40f;
            int most = Math.Max(8, (int)(w / Math.Max(1, one)));
            var to = new List<string>();
            foreach (var l in source)
            {
                string left = l;
                while (left.Length > most)
                {
                    int at = left.LastIndexOf(' ', most - 1, most / 2);
                    at = at <= 0 ? most : at + 1;
                    if (at < left.Length && char.IsLowSurrogate(left[at])) at--;
                    to.Add(left.Substring(0, at)); left = left.Substring(at);
                }
                to.Add(left);
            }
            lines = to;
            sc.Fit();
        }

        public void Wheel(int delta) => sc.Wheel(delta, Lh * 3);
        public void Key(Keys k)
        {
            int page = Math.Max(1, Height - 2 * Lh);
            if (k == Keys.Down) sc.Wheel(-120, Lh * 2);
            else if (k == Keys.Up) sc.Wheel(120, Lh * 2);
            else if (k == Keys.PageDown) sc.Wheel(-120, page);
            else if (k == Keys.PageUp) sc.Wheel(120, page);
            else if (k == Keys.Home) sc.JumpTo(0);
            else if (k == Keys.End) sc.JumpTo(int.MaxValue / 4);
        }

        IEnumerable<(string text, Rectangle at)> Seen()
        {
            int lh = Lh, top = S(14) - sc.Value;
            for (int i = Math.Max(0, (-top) / lh); i < lines.Count && top + i * lh < Height; i++)
                if (lines[i].Length > 0) yield return (lines[i], new Rectangle(S(18), top + i * lh, Math.Max(1, Width - 2 * S(18)), lh));
        }

        void IGlassy.Compose(GlassPen p)
        {
            p.Fill(new RectangleF(0, 0, Width, Height), S(14), Kit.Alpha(Color.Black, .28));
            using (p.Fade(new RectangleF(0, 0, Width, Height), sc.Value, Tall - Height - sc.Value))
            foreach (var (text, at) in Seen()) p.Text(text, font, at, Kit.Mix(Theme.Sub, Theme.Text, .75), Ux.L & ~TextFormatFlags.EndEllipsis);
            p.Record(g => sc.DrawBar(g));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (ListEnds.Fade(e.Graphics, this, ClientRectangle, sc.Value, Tall - Height - sc.Value, s))
            foreach (var (text, at) in Seen()) Ux.Text(e.Graphics, text, font, at, Theme.Text, Ux.L & ~TextFormatFlags.EndEllipsis);
            sc.DrawBar(e.Graphics);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (sc != null) { Wrap(); sc.Fit(); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); sc.MouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); sc.MouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void Dispose(bool disposing) { if (disposing) { sc.Dispose(); font.Dispose(); } base.Dispose(disposing); }
    }

    // a PDF's pages. A PDF is too risky to take apart inside Refill, so Windows' own PDF reader does it in a process of its
    // own (Windows.Data.Pdf, through PowerShell like the OCR) and hands over pictures, one by one. Until the first one
    // arrives the Gallery's small preview stands in for it.
    sealed class LookPages : Control, IGlassy, ILook
    {
        public const int MaxPages = 40;
        sealed class Leaf { public string File; public Size Size; public Bitmap B; public bool Asked; public readonly LookTex Tex = new LookTex(); public void Free() { B?.Dispose(); B = null; Asked = false; Tex.Dispose(); } }
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 60 };
        readonly string dir = Path.Combine(Path.GetTempPath(), "Refill-pages-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        readonly List<Leaf> pages = new List<Leaf>();
        readonly Leaf stand = new Leaf();
        readonly SmoothScroller sc;
        readonly Font fNote;
        readonly float s;
        readonly string path;
        readonly CancellationToken stop;
        string note = "Loading pages…";
        bool finished;
        int total = -1;
        public event Action<string> Failed;
        public int PagesForTest => pages.Count;
        public bool ShowsForTest => pages.Any(l => l.B != null);
        public double FirstMs = -1;    // tests: when the first real page was on screen, in ms after quick look was opened
        readonly Stopwatch since = Stopwatch.StartNew();
        int S(float v) => (int)Math.Round(v * s);

        internal const string Script = @"param([string]$src, [string]$dir, [int]$max, [int]$width)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]
$null = [Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
$methods = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 }
$asTask = ($methods | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asAction = ($methods | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
function Await($op, [Type]$t) { $task = $asTask.MakeGenericMethod($t).Invoke($null, @($op)); $task.Wait(-1) | Out-Null; $task.Result }
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($src)) ([Windows.Storage.StorageFile])
$doc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
[IO.File]::WriteAllText((Join-Path $dir 'count.txt'), [string]$doc.PageCount)
for ($i = 0; $i -lt [Math]::Min($doc.PageCount, $max); $i++) {
  $page = $doc.GetPage($i)
  $stream = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
  $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
  $opt.DestinationWidth = $width
  $asAction.Invoke($null, @($page.RenderToStreamAsync($stream, $opt))).Wait(-1) | Out-Null
  $net = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream.GetInputStreamAt(0))
  $tmp = Join-Path $dir ('p' + $i + '.tmp')
  $out = [IO.File]::Create($tmp); $net.CopyTo($out); $out.Close()
  [IO.File]::Move($tmp, (Join-Path $dir ('p' + $i + '.png')))
  $page.Dispose(); $stream.Dispose()
}
";

        public LookPages(float scale, string path, Bitmap thumb, CancellationToken stop)
        {
            s = scale; this.path = path; this.stop = stop;
            stand.B = thumb; if (thumb != null) stand.Size = thumb.Size;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            fNote = Theme.Body(10f);
            sc = new SmoothScroller(this, () => Tall - Height) { S = S };
            poll.Tick += (o, e) => { try { Take(); } catch (Exception ex) { Log.Crash(ex); poll.Stop(); } };
        }

        public void Begin()
        {
            var ui = UiTasks.Here;
            int width = Math.Max(700, Math.Min(1800, Leafs));
            Task.Run(() =>
            {
                try
                {
                    // a quick walk with the arrows starts no PDF reader for each one passed
                    if (stop.WaitHandle.WaitOne(120)) return;
                    Directory.CreateDirectory(dir);
                    string script = Path.Combine(dir, "pages.ps1");
                    File.WriteAllText(script, Script, new UTF8Encoding(false));
                    var r = Proc.Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(script) + " -src " + EnginePacks.Q(Path.GetFullPath(path)) + " -dir " + EnginePacks.Q(dir) + " -max " + MaxPages + " -width " + width, stop, null, 180000);
                    if (r.Exit != 0) Log.Write("quick look pdf: " + r.Err);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("quick look pdf: " + ex.Message); }
            }).ContinueWith(_ => { finished = true; if (IsDisposed) Clean(); }, ui);
            poll.Start();
        }

        // the pages that have arrived since the last look
        void Take()
        {
            if (total < 0 && File.Exists(Path.Combine(dir, "count.txt")) && int.TryParse(File.ReadAllText(Path.Combine(dir, "count.txt")).Trim(), out var n)) total = n;
            bool was = finished;
            while (pages.Count < MaxPages)
            {
                string f = Path.Combine(dir, "p" + pages.Count + ".png");
                if (!File.Exists(f)) break;
                pages.Add(new Leaf { File = f, Size = PngSize(f) });
                Invalidate();
            }
            if (!was) return;
            poll.Stop();
            // Windows couldn't take it apart (a password, a damaged file)
            if (pages.Count == 0) { Failed?.Invoke("Couldn't show the pages. It may need a password."); return; }
            note = total > pages.Count ? "The first " + pages.Count + " of " + total + " pages. Open it to see the rest." : null;
            sc.Fit(); Invalidate();
        }

        static Size PngSize(string f)
        {
            var h = new byte[24];
            using (var fs = File.OpenRead(f)) if (fs.Read(h, 0, 24) < 24) return new Size(100, 141);
            return new Size(Math.Max(1, h[16] << 24 | h[17] << 16 | h[18] << 8 | h[19]), Math.Max(1, h[20] << 24 | h[21] << 16 | h[22] << 8 | h[23]));
        }

        int Gap => S(12);
        int Leafs => Math.Max(1, Math.Min(S(980), Width - 2 * S(20)));
        List<(Leaf leaf, Rectangle at)> Laid()
        {
            var to = new List<(Leaf, Rectangle)>();
            int w = Leafs, x = (Width - w) / 2, y = 0;
            foreach (var l in pages.Count > 0 ? pages : stand.B != null ? new List<Leaf> { stand } : new List<Leaf>())
            {
                int h = (int)((long)w * l.Size.Height / Math.Max(1, l.Size.Width));
                to.Add((l, new Rectangle(x, y, w, h)));
                y += h + Gap;
            }
            return to;
        }
        int Tall { get { var l = Laid(); return (l.Count > 0 ? l[l.Count - 1].at.Bottom : 0) + (finished && note != null ? S(44) : 0); } }

        // pages near the view are kept ready, the rest are let go of
        List<(Leaf leaf, Rectangle at)> Near()
        {
            var seen = new List<(Leaf, Rectangle)>();
            foreach (var (l, r0) in Laid())
            {
                var r = r0; r.Offset(0, -sc.Value);
                bool near = r.Bottom > -Height && r.Top < 2 * Height;
                if (!near) { if (l != stand && l.B != null) l.Free(); continue; }
                Want(l, r.Size);
                if (r.Bottom > 0 && r.Top < Height) seen.Add((l, r));
            }
            return seen;
        }

        void Want(Leaf l, Size box)
        {
            if (l == stand || l.Asked) return;
            l.Asked = true;
            var ui = UiTasks.Here;
            Task.Run(() => LookIo.Picture(l.File, box, out _)).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Hidden(t.Exception.GetBaseException()); return; }
                if (IsDisposed || !l.Asked) { t.Result.Dispose(); return; }
                l.B = t.Result;
                // a first page with nothing to see on it (white words on no background, say) is said, never shown as a silent white sheet
                if (pages.Count > 0 && l == pages[0] && Blank(l.B)) empty = "This page comes out empty here. Open shows it in its own app.";
                Invalidate();
            }, ui);
        }
        string empty;
        public string EmptyForTest => empty;

        static bool Blank(Bitmap b)
        {
            int one = b.GetPixel(b.Width / 2, b.Height / 2).ToArgb(), stepX = Math.Max(1, b.Width / 160), stepY = Math.Max(1, b.Height / 400);
            for (int y = 0; y < b.Height; y += stepY)
                for (int x = 0; x < b.Width; x += stepX)
                {
                    var c = b.GetPixel(x, y); var m = Color.FromArgb(one);
                    if (Math.Abs(c.R - m.R) + Math.Abs(c.G - m.G) + Math.Abs(c.B - m.B) > 12) return false;
                }
            return true;
        }

        public void Wheel(int delta) => sc.Wheel(delta, S(110));
        public void Key(Keys k)
        {
            if (k == Keys.Down) sc.Wheel(-120, S(90));
            else if (k == Keys.Up) sc.Wheel(120, S(90));
            else if (k == Keys.PageDown) sc.Wheel(-120, Height * .9f);
            else if (k == Keys.PageUp) sc.Wheel(120, Height * .9f);
            else if (k == Keys.Home) sc.JumpTo(0);
            else if (k == Keys.End) sc.JumpTo(int.MaxValue / 4);
        }

        Rectangle NoteBox(bool any) => any ? new Rectangle(0, Tall - sc.Value - S(36), Width, S(28)) : new Rectangle(0, 0, Width, Height);

        void IGlassy.Compose(GlassPen p)
        {
            var near = Near();
            using (p.Fade(new RectangleF(0, 0, Width, Height), sc.Value, Tall - Height - sc.Value))
            foreach (var (l, r) in near)
            {
                p.Fill(r, S(6), l.B != null && l != stand ? Color.White : Kit.Alpha(Color.White, .1));
                if (l.B != null) { p.Whole(l.Tex.Take(p, l.B), r, S(6)); if (l != stand && FirstMs < 0) FirstMs = since.Elapsed.TotalMilliseconds; }
                else p.Loading(r, S(6), .05f);
                if (empty != null && pages.Count > 0 && l == pages[0]) p.Text(empty, fNote, new RectangleF(r.X, Math.Max(r.Y, 0) + S(40), r.Width, S(28)), Color.FromArgb(110, 110, 116), Ux.C);
            }
            if (note != null && (near.Count == 0 || finished)) p.Text(note, fNote, NoteBox(near.Count > 0), Theme.Sub, Ux.C);
            p.Record(g => sc.DrawBar(g));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var near = Near();
            using (ListEnds.Fade(g, this, ClientRectangle, sc.Value, Tall - Height - sc.Value, s))
            foreach (var (l, r) in near) if (l.B != null) g.DrawImage(l.B, r); else Theme.Fill(g, r, Theme.CardHover, S(4));
            if (empty != null && near.Count > 0 && pages.Count > 0 && near[0].leaf == pages[0]) Ux.Text(g, empty, fNote, new Rectangle(near[0].at.X, Math.Max(near[0].at.Y, 0) + S(40), near[0].at.Width, S(28)), Color.FromArgb(110, 110, 116), Ux.C);
            if (note != null && (near.Count == 0 || finished)) Ux.Text(g, note, fNote, NoteBox(near.Count > 0), Theme.Sub, Ux.C);
            sc.DrawBar(g);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); sc?.Fit(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); sc.MouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); sc.MouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }

        void Clean() { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); } }   // our own temp pages

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                poll.Dispose(); sc.Dispose(); fNote.Dispose(); stand.Free();
                foreach (var p in pages) p.Free();
                pages.Clear();
            }
            base.Dispose(disposing);
            if (disposing) Clean();
        }
    }

    // a font file: its name and a few sample lines in it. Read into memory, so the file itself stays free.
    sealed class LookFont : Control, IPictured, ILook
    {
        const long Most = 60L << 20;
        PrivateFontCollection fonts; IntPtr held;
        readonly float s;
        readonly string path;
        readonly CancellationToken stop;
        public event Action<string> Failed;
        public LookFont(float scale, string path, CancellationToken stop)
        {
            s = scale; this.path = path; this.stop = stop;
            Enabled = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        public void Begin()
        {
            var ui = UiTasks.Here;
            Task.Run(() => new FileInfo(path).Length > Most ? null : File.ReadAllBytes(path)).ContinueWith(t =>
            {
                if (IsDisposed || stop.IsCancellationRequested) return;
                try
                {
                    var b = t.Result ?? throw new IOException("too big");
                    held = Marshal.AllocCoTaskMem(b.Length);
                    Marshal.Copy(b, 0, held, b.Length);
                    fonts = new PrivateFontCollection();
                    fonts.AddMemoryFont(held, b.Length);
                    if (fonts.Families.Length == 0) throw new IOException("no family in it");
                    Invalidate();
                }
                catch (Exception ex) { Log.Write("quick look font: " + ex.Message); Failed?.Invoke("Windows can't draw this font."); }
            }, ui);
        }
        public void Wheel(int delta) { }
        public void Key(Keys k) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (!GlassPen.Baking) g.Clear(BackColor);
            var family = fonts?.Families.FirstOrDefault();
            if (family == null) return;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float x = 20 * s, y = 20 * s;
            using (var brush = new SolidBrush(Theme.Text))
                try
                {
                    var style = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.First(family.IsStyleAvailable);
                    foreach (var (text, size) in new[] { (family.Name, 30f), ("AaBbCcDdEeFfGgHhIiJjKkLlMm", 24f), ("NnOoPpQqRrSsTtUuVvWwXxYyZz", 24f), ("0123456789  . , ; : ! ? & @ # %", 20f), ("The quick brown fox jumps over the lazy dog", 18f), ("أبجد هوز حطي كلمن", 20f) })
                        using (var f = new Font(family, size * s, style, GraphicsUnit.Pixel))
                        {
                            g.DrawString(text, f, brush, x, y);
                            y += f.GetHeight(g) + 10 * s;
                        }
                }
                catch (Exception ex) { Log.Write("quick look font: " + Path.GetFileName(path) + ": " + ex.Message); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { fonts?.Dispose(); fonts = null; if (held != IntPtr.Zero) { Marshal.FreeCoTaskMem(held); held = IntPtr.Zero; } }
            base.Dispose(disposing);
        }
    }

    // anything else, or a file that wouldn't open: Windows' own preview if it has one, else its ending, with a line saying why
    sealed class LookCard : Control, IPictured, ILook
    {
        readonly float s;
        readonly string path, why;
        readonly CancellationToken stop;
        Bitmap thumb;
        public event Action IsText;    // it turned out to be plain words
        public event Action<string> Failed { add { } remove { } }
        public string WhyForTest => why;
        public LookCard(float scale, string path, string why, CancellationToken stop)
        {
            s = scale; this.path = path; this.why = why; this.stop = stop;
            Enabled = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        public void Begin()
        {
            if (why != null) return;
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                if (LooksLikeText(path)) return (true, (Bitmap)null);
                return (false, RowThumbs.KindOf(path) != null ? RowThumbs.LoadAny(path, 700) : VideoProbe.Thumb(path, 700));
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Hidden(t.Exception.GetBaseException()); return; }
                if (IsDisposed || stop.IsCancellationRequested) { t.Result.Item2?.Dispose(); return; }
                if (t.Result.Item1) IsText?.Invoke();
                else { thumb = t.Result.Item2; Invalidate(); }
            }, ui);
        }
        public void Wheel(int delta) { }
        public void Key(Keys k) { }

        static bool LooksLikeText(string path)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buf = new byte[4096];
                    int n = f.Read(buf, 0, buf.Length);
                    return n > 0 && Array.IndexOf(buf, (byte)0, 0, n) < 0;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (!GlassPen.Baking) g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var area = new Rectangle(0, 0, Width, Math.Max(1, Height - (int)(60 * s)));
            if (thumb != null)
            {
                float k = Math.Min(1f, Math.Min((area.Width - 40 * s) / thumb.Width, (area.Height - 40 * s) / thumb.Height));
                float w = thumb.Width * k, h = thumb.Height * k;
                g.DrawImage(thumb, (area.Width - w) / 2, (area.Height - h) / 2, w, h);
            }
            else
                using (var big = Theme.UiSemi(28f))
                    Ux.Text(g, Formats.Ext(path).Length > 0 ? Formats.Ext(path).ToUpperInvariant() : "FILE", big, area, GalleryView.TypeColour(path), Ux.C);
            using (var f = Theme.Body(10.5f))
                Ux.Text(g, why ?? "No preview for this kind of file. Open shows it in its app.", f, new Rectangle((int)(12 * s), Height - (int)(52 * s), Width - (int)(24 * s), (int)(28 * s)), Theme.Sub, Ux.C);
        }
        protected override void Dispose(bool disposing) { if (disposing) { thumb?.Dispose(); thumb = null; } base.Dispose(disposing); }
    }
}
