using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The quick look window: one file (arrows walk the list) or two side by side. Space or Esc closes it.
    sealed class QuickLookForm : Form, IScaled
    {
        readonly QuickLookRequest req;
        readonly ConvertOptions cv;
        readonly Action<string> tell;
        readonly float s;
        readonly Panel body = new SPanel();
        readonly SLabel title, info;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        readonly List<PlayerAction> actions = new List<PlayerAction>();
        bool video;   // one video or song: the title bar is the only bar, the picture fills the window
        readonly CancellationTokenSource gone = new CancellationTokenSource();
        CancellationTokenSource viewing;
        int index;

        readonly LogoMark logo = new LogoMark();
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        public IEnumerable<string> ButtonsForTest => actions.Select(a => a.Name);
        public VideoPlayer PlayerForTest => body.Controls.OfType<VideoPlayer>().FirstOrDefault();
        public bool HeaderForTest => logo.Visible || title.Visible || buttons.Count > 0;
        public void ShowForTest() => ShowFile();
        string Current => req.Files[index].path;
        bool CanChange => req.Files[index].canChange;
        bool Comparing => req.Compare && req.Files.Count >= 2;

        public QuickLookForm(QuickLookRequest req, ConvertOptions cv, Action<string> tell)
        {
            this.req = req; this.cv = cv; this.tell = tell; s = req.Scale; index = req.Index;
            Text = "Quick look";
            Icon = Theme.AppIcon;
            BackColor = Theme.Bg;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = true;
            var wa = req.Screen.Width > 100 ? req.Screen : Screen.PrimaryScreen.WorkingArea;
            var size = new Size(Math.Min(wa.Width - S(40), Math.Max(S(640), wa.Width * (req.Compare ? 85 : 65) / 100)), Math.Min(wa.Height - S(40), Math.Max(S(440), wa.Height * 75 / 100)));
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2, size.Width, size.Height);
            MinimumSize = new Size(Math.Min(S(520), wa.Width), Math.Min(S(360), wa.Height));
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            title = new SLabel { Font = Theme.UiSemi(11.5f), ForeColor = Theme.Text, BackColor = Theme.Bg, AutoEllipsis = true, UseMnemonic = false };
            info = new SLabel { Font = Theme.Ui(9f), ForeColor = Theme.Sub, BackColor = Theme.Bg, AutoEllipsis = true, UseMnemonic = false };
            body.BackColor = Theme.Bg;
            Controls.Add(logo); Controls.Add(title); Controls.Add(info); Controls.Add(body);
            Resize += (o, e) => LayoutAll();
        }

        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); }
        // the window's own gradient behind the name and the buttons, as in the main window
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) Native.SetForegroundWindow(Handle);
            ShowFile();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.ApplyTitleBar(Handle); }

        protected override void WndProc(ref Message m)
        {
            // Minibar stopping or updating Refill: this window is Refill.exe too, so it lets go of the file
            if (m.Msg == Native.WM_EXIT) { Close(); return; }
            base.WndProc(ref m);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            gone.Cancel();
            ClearBody();
            base.OnFormClosed(e);
        }

        void ClearBody()
        {
            viewing?.Cancel();
            foreach (var c in body.Controls.Cast<Control>().ToList())
            {
                if (c is VideoPlayer v) try { v.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
                body.Controls.Remove(c);
                c.Dispose();
            }
        }

        void ShowFile()
        {
            ClearBody();
            viewing = CancellationTokenSource.CreateLinkedTokenSource(gone.Token);
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            actions.Clear();
            string path = Current, ext = Formats.Ext(path);
            video = !Comparing && File.Exists(path) && GalleryItem.IsPlayable(path);
            logo.Visible = title.Visible = info.Visible = !video;
            Text = video ? Path.GetFileName(path) + (req.Files.Count > 1 ? "  ·  " + (index + 1) + " of " + req.Files.Count : "") : "Quick look";
            if (Comparing)
            {
                title.Text = Path.GetFileName(req.Files[0].path) + "   and   " + Path.GetFileName(req.Files[1].path);
                info.Text = Facts(req.Files[0].path) + "      |      " + Facts(req.Files[1].path);
            }
            else
            {
                title.Text = Path.GetFileName(path);
                info.Text = Facts(path) + (req.Files.Count > 1 ? "  ·  " + (index + 1) + " of " + req.Files.Count + ", arrows for the next" : "") + "  ·  Space closes";
                // the same names in the same order as the right-click menu
                Act(FileMenu.OpenName, FileMenu.OpenGlyph, () => Send("open", "", Current), true);
                Act(FileMenu.CopyName, Glyphs.Copy, CopyFile);
                if (CanChange)
                {
                    Act(FileMenu.CutName, FileMenu.CutGlyph, CutFile);
                    Act(FileMenu.RenameName, FileMenu.RenameGlyph, () => Send("rename", "", Current));
                }
                Act(FileMenu.DeleteName, Glyphs.Recycle, () => Send("delete", "", Current));   // a look-only folder: Refill says how to allow it
                if (req.Converter && Formats.CanConvert(path)) Act("Convert to", Glyphs.Convert, () => ConvertMenu(ext));
                if (CanChange) Act("Move to", Glyphs.Move, () => Send("move", "", Current));
                if (GalleryItem.IsPicture(path)) Act("Copy text", null, CopyText);
            }
            LayoutAll();
            if (Comparing)
            {
                var a = View(req.Files[0].path, viewing.Token);
                var b = View(req.Files[1].path, viewing.Token);
                body.Controls.Add(a); body.Controls.Add(b);
                LayoutAll();
                Start(a); Start(b);
            }
            else
            {
                var v = View(path, viewing.Token);
                if (video && v is VideoPlayer player) player.Actions.AddRange(actions);
                body.Controls.Add(v);
                LayoutAll();
                Start(v);
            }
        }

        static void Start(Control c) { if (c is VideoPlayer v) v.Start(); else c.Focus(); }

        // one file action: a button under the name, or an icon on the player's bar when the file plays
        void Act(string text, string glyph, Action click, bool primary = false)
        {
            actions.Add(new PlayerAction { Name = text, Glyph = glyph, Run = () => { try { click(); } catch (Exception ex) { Log.Crash(ex); } } });
            if (!video) Button(text, click, primary);
        }

        void Button(string text, Action click, bool primary)
        {
            var b = new FlatBtn(text, s, primary) { TakesFocus = false };
            b.Width = TextRenderer.MeasureText(text, b.Font).Width + S(28);
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            buttons.Add(b);
            Controls.Add(b);
        }

        // the name beside the logo, one row of buttons of one width under it, then the file
        void LayoutAll()
        {
            if (video)
            {
                body.SetBounds(0, 0, ClientSize.Width, ClientSize.Height);
                foreach (Control c in body.Controls) c.Bounds = body.ClientRectangle;
                return;
            }
            int pad = S(16), inner = Math.Max(1, ClientSize.Width - 2 * pad), mark = S(36);
            logo.SetBounds(pad, S(12), mark, mark);
            int tx = pad + mark + S(10);
            title.SetBounds(tx, S(8), Math.Max(1, ClientSize.Width - pad - tx), S(26));
            info.SetBounds(tx, S(34), Math.Max(1, ClientSize.Width - pad - tx), S(20));
            int top = S(62);
            if (buttons.Count > 0)
            {
                int gap = S(6), wide = buttons.Max(b => TextRenderer.MeasureText(b.Text, b.Font).Width) + S(28), per = Math.Max(1, Math.Min(buttons.Count, (inner + gap) / (wide + gap)));
                int w = Math.Min(wide, (inner - (per - 1) * gap) / per), h = buttons[0].Height;
                for (int i = 0; i < buttons.Count; i++) buttons[i].SetBounds(pad + i % per * (w + gap), top + i / per * (h + gap), Math.Max(1, w), h);
                top += (buttons.Count + per - 1) / per * (h + gap) + S(4);
            }
            body.SetBounds(pad, top, inner, Math.Max(1, ClientSize.Height - top - pad));
            var views = body.Controls.Cast<Control>().ToList();
            if (views.Count == 1) views[0].Bounds = body.ClientRectangle;
            else if (views.Count == 2)
            {
                int w = (body.Width - S(10)) / 2;
                views[0].SetBounds(0, 0, w, body.Height);
                views[1].SetBounds(w + S(10), 0, body.Width - w - S(10), body.Height);
            }
        }

        static string Facts(string path)
        {
            try
            {
                var f = new FileInfo(path);
                if (!f.Exists) return "Not there any more";
                return Cleanup.Size(f.Length) + "  ·  " + f.LastWriteTime.ToString("d MMM yyyy, HH:mm");
            }
            catch { return ""; }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            if (keyData == Keys.Space || keyData == Keys.Escape) { Close(); return true; }
            if ((keyData == Keys.Left || keyData == Keys.Right) && !Comparing && req.Files.Count > 1)
            {
                index = (index + (key == Keys.Right ? 1 : req.Files.Count - 1)) % req.Files.Count;
                ShowFile();
                return true;
            }
            // Ctrl+C copies picked text when there is some, else the file
            if (keyData == (Keys.Control | Keys.C) && !body.Controls.Cast<Control>().SelectMany(c => c.Controls.OfType<TextBox>()).Any(t => t.SelectionLength > 0))
            { CopyFile(); return true; }
            if (!Comparing)
            {
                if (keyData == Keys.Enter) { Send("open", "", Current); return true; }
                if (keyData == Keys.F2 && CanChange) { Send("rename", "", Current); return true; }
                if (keyData == Keys.Delete) { Send("delete", "", Current); return true; }
                if (keyData == (Keys.Control | Keys.X) && CanChange && !body.Controls.Cast<Control>().SelectMany(c => c.Controls.OfType<TextBox>()).Any(t => t.SelectionLength > 0)) { CutFile(); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Send(string verb, string arg, string path)
        {
            tell("act\t" + verb + "\t" + arg + "\t" + path);
            Close();
        }

        void CopyFile()
        {
            if (FileActions.ToClipboard(new[] { Current }, false)) Say("Copied the file");
        }

        void CutFile()
        {
            if (CanChange && FileActions.ToClipboard(new[] { Current }, true)) Say("Cut. Paste it where it should go.");
        }

        void Say(string text)
        {
            info.Text = text;
            if (video) PlayerForTest?.Flash(text.StartsWith("Cut") ? "Cut" : "Copied");
        }

        void ConvertMenu(string ext)
        {
            var m = Menus.Make(s);
            m.Head("Convert to", s);
            string path = Current;
            foreach (var t in Formats.Ordered(ext).Take(8)) { var target = t; m.Item(Formats.TargetLabel(target, ext), () => Send("convert", target, path), s); }
            m.Pop();
        }

        void CopyText()
        {
            string path = Current;
            info.Text = "Reading the text…";
            var ct = viewing.Token;
            var ui = UiTasks.Here;
            Task.Run(() => Ocr.Read(path, cv.UseTesseract ? Eng.Tesseract : Eng.BuiltIn, cv.OcrLang, ct).Text)
                .ContinueWith(t =>
                {
                    if (IsDisposed || ct.IsCancellationRequested) return;
                    if (t.IsFaulted) { info.Text = t.Exception.GetBaseException().Message; return; }
                    if (string.IsNullOrWhiteSpace(t.Result)) { info.Text = "No text found in this picture."; return; }
                    try { Clipboard.SetText(t.Result); info.Text = "Copied the text from the picture"; }
                    catch (Exception ex) { Log.Crash(ex); info.Text = "Couldn't put it on the clipboard."; }
                }, ui);
        }

        // ------------------------------------------------------------ one view per kind of file
        static readonly string[] TextEndings = { "txt", "md", "markdown", "log", "nfo", "csv", "tsv", "json", "xml", "html", "htm", "css", "js", "ts", "jsx", "tsx", "py", "java", "cs", "c", "cpp", "h", "hpp", "rs", "go", "rb", "php", "sh", "bat", "cmd", "ps1", "ini", "cfg", "yml", "yaml", "toml", "sql", "srt", "vtt", "ass", "tex", "kt", "swift", "m", "r", "asm", "s", "v", "vhd", "svg" };

        Control View(string path, CancellationToken ct)
        {
            string ext = Formats.Ext(path);
            if (!File.Exists(path)) return new LookCard(s, path, "It isn't there any more.");
            if (GalleryItem.IsPlayable(path))
            {
                var v = new VideoPlayer(path, s) { Bare = true };
                v.Closed += () => BeginInvoke((Action)Close);
                v.OpenOutside += p => BeginInvoke((Action)(() => Send("open", "", p)));
                return v;
            }
            if (ext == "pdf") return new LookPages(s, path, ct);
            if (GalleryItem.IsPicture(path) && ext != "svg") return new LookPicture(s, path, ct);
            if (ext == "ttf" || ext == "otf") return new LookFont(s, path);
            if (Unpack.IsArchive(path))
                return TextView(() =>
                {
                    var files = Unpack.Peek(path, out var error);
                    if (error != null) return error;
                    var sb = new StringBuilder();
                    sb.AppendLine(files.Count == 1 ? "1 file inside" : files.Count + " files inside").AppendLine();
                    foreach (var f in files.Take(3000)) sb.AppendLine(f.name + (f.size >= 0 ? "    " + Fmt.Bytes(f.size) : ""));
                    if (files.Count > 3000) sb.AppendLine("and " + (files.Count - 3000) + " more");
                    return sb.ToString();
                }, false, ct);
            if (TextEndings.Contains(ext) || LooksLikeText(path)) return TextView(() => ReadStart(path), true, ct);
            return new LookCard(s, path, null);
        }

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
            catch { return false; }
        }

        public const int TextLimit = 256 * 1024;
        public static string ReadStart(string path)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(f, Encoding.UTF8, true))
            {
                var buf = new char[TextLimit];
                int n = r.ReadBlock(buf, 0, buf.Length);
                string text = new string(buf, 0, n).Replace("\r\n", "\n").Replace("\n", "\r\n");
                return r.Peek() >= 0 ? text + "\r\n\r\n(only the start of the file is shown)" : text;
            }
        }

        Control TextView(Func<string> read, bool code, CancellationToken ct)
        {
            var box = new TextBox { Multiline = true, ReadOnly = true, WordWrap = !code, ScrollBars = code ? ScrollBars.Both : ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill, MaxLength = 0, Text = "Loading…" };
            box.Font = code ? new Font("Consolas", 10f * s, GraphicsUnit.Point) : Theme.Ui(10f);
            box.Disposed += (o, e) => box.Font.Dispose();
            var frame = new Panel { BackColor = Theme.Card, Padding = new Padding(S(12)) };
            frame.Controls.Add(box);
            Ux.Dark(frame);
            var ui = UiTasks.Here;
            Task.Run(read).ContinueWith(t =>
            {
                if (ct.IsCancellationRequested || box.IsDisposed) return;
                box.Text = t.IsFaulted ? "Couldn't read this file." : t.Result;
                box.Select(0, 0);
            }, ui);
            return frame;
        }
    }

    // Refill's logo beside the name (a control of its own, so the glass draws it too)
    sealed class LogoMark : Control
    {
        public LogoMark()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Bg;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            Theme.Back(e.Graphics, this);
            Theme.DrawLogo(e.Graphics, new RectangleF(0, 0, Width, Height));
        }
    }

    // a picture, fitted; a GIF keeps moving. Loaded off the window's thread and held in memory, so the file stays free.
    sealed class LookPicture : PictureBox
    {
        MemoryStream held;
        public LookPicture(float s, string path, CancellationToken ct)
        {
            SizeMode = PictureBoxSizeMode.Zoom;
            BackColor = Theme.Card;
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                if (Formats.Ext(path) == "gif" && new FileInfo(path).Length < 60L << 20)
                {
                    var ms = new MemoryStream(File.ReadAllBytes(path));
                    return (Image.FromStream(ms), ms);
                }
                Bitmap b = null;
                try { b = ImageProbe.Thumb(path, 3000); } catch (Exception hid) { Log.Hidden(hid); }
                if (b == null) using (var img = ImageIo.Load(path)) b = new Bitmap(img);
                return ((Image)b, (MemoryStream)null);
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) { if (!IsDisposed) Controls.Add(new LookCard(s, path, "Couldn't open this picture.") { Dock = DockStyle.Fill }); return; }
                if (IsDisposed || ct.IsCancellationRequested) { t.Result.Item1?.Dispose(); t.Result.Item2?.Dispose(); return; }
                held = t.Result.Item2;
                Image = t.Result.Item1;
            }, ui);
        }
        protected override void Dispose(bool disposing)
        {
            var img = Image;
            base.Dispose(disposing);
            if (disposing) { img?.Dispose(); held?.Dispose(); }
        }
    }

    // a PDF's pages, rendered by Windows' own PDF reader (Windows.Data.Pdf, through PowerShell like the OCR), one by one
    sealed class LookPages : Panel
    {
        public const int MaxPages = 40;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 150 };
        readonly string dir = Path.Combine(Path.GetTempPath(), "Refill-pages-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        readonly List<Image> pages = new List<Image>();
        readonly SLabel note;
        readonly float s;
        readonly string path;
        bool finished;
        int total = -1;

        const string Script = @"param([string]$src, [string]$dir, [int]$max, [int]$width)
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

        public LookPages(float scale, string path, CancellationToken ct)
        {
            s = scale; this.path = path;
            AutoScroll = true;
            BackColor = Theme.Card;
            Ux.Dark(this);
            note = new SLabel { Text = "Loading pages…", Font = Theme.Ui(10f), ForeColor = Theme.Sub, BackColor = Theme.Card, AutoSize = true, Location = new Point((int)(16 * s), (int)(16 * s)) };
            Controls.Add(note);
            poll.Tick += (o, e) => { try { Take(); } catch (Exception ex) { Log.Crash(ex); poll.Stop(); } };
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string script = Path.Combine(dir, "pages.ps1");
                    File.WriteAllText(script, Script, new UTF8Encoding(false));
                    var r = Proc.Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(script) + " -src " + EnginePacks.Q(Path.GetFullPath(path)) + " -dir " + EnginePacks.Q(dir) + " -max " + MaxPages + " -width 1400", ct, null, 180000);
                    if (r.Exit != 0) Log.Write("quick look pdf: " + r.Err);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("quick look pdf: " + ex.Message); }
            }, ct).ContinueWith(_ => { finished = true; if (IsDisposed) Clean(); }, ui);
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
                var img = Image.FromStream(new MemoryStream(File.ReadAllBytes(f)));
                pages.Add(img);
                Controls.Add(new PictureBox { Image = img, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White });
                Place();
            }
            if (pages.Count > 0) note.Visible = false;
            if (!was) return;
            poll.Stop();
            if (pages.Count == 0)
            {
                // Windows couldn't render it (a password, a damaged file): its own preview, or what it is
                note.Visible = false;
                Controls.Add(new LookCard(s, path, "Couldn't show the pages. It may need a password.") { Dock = DockStyle.Fill });
            }
            else if (total > pages.Count)
            {
                note.Text = "The first " + pages.Count + " of " + total + " pages. Open it to see the rest.";
                note.Visible = true;
                Place();
            }
        }

        void Place()
        {
            int gap = (int)(10 * s), w = Math.Max(1, ClientSize.Width - 2 * gap - SystemInformation.VerticalScrollBarWidth), y = gap + AutoScrollPosition.Y;
            foreach (var box in Controls.OfType<PictureBox>())
            {
                int h = (int)((long)w * box.Image.Height / Math.Max(1, box.Image.Width));
                box.SetBounds(gap, y, w, h);
                y += h + gap;
            }
            if (finished && total > pages.Count) note.Location = new Point(gap, y);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (pages != null) Place(); }

        void Clean() { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); } }   // our own temp pages

        protected override void Dispose(bool disposing)
        {
            if (disposing) poll.Dispose();
            base.Dispose(disposing);
            if (!disposing) return;
            foreach (var p in pages) p.Dispose();
            pages.Clear();
            Clean();
        }
    }

    // a font file: its name and a few sample lines in it
    sealed class LookFont : Control
    {
        readonly PrivateFontCollection fonts = new PrivateFontCollection();
        readonly float s;
        readonly string path;
        public LookFont(float scale, string path)
        {
            s = scale; this.path = path;
            BackColor = Theme.Card;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            try { fonts.AddFontFile(path); } catch (Exception ex) { Log.Write("quick look font: " + ex.Message); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float x = 20 * s, y = 20 * s;
            using (var brush = new SolidBrush(Theme.Text))
            {
                try
                {
                    var family = fonts.Families.FirstOrDefault();
                    if (family == null) { using (var f = Theme.Ui(10f)) g.DrawString("Windows can't draw this font.", f, brush, x, y); return; }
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
        }
        protected override void Dispose(bool disposing) { if (disposing) fonts.Dispose(); base.Dispose(disposing); }
    }

    // anything else: Windows' own preview if it has one, else its ending, with a line saying why when there's a reason
    sealed class LookCard : Control
    {
        readonly float s;
        readonly string path, why;
        Bitmap thumb;
        public LookCard(float scale, string path, string why)
        {
            s = scale; this.path = path; this.why = why;
            BackColor = Theme.Card;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            if (File.Exists(path) && why == null)
            {
                var ui = UiTasks.Here;
                Task.Run(() => RowThumbs.KindOf(path) != null ? RowThumbs.LoadAny(path, 700) : VideoProbe.Thumb(path, 700))
                    .ContinueWith(t => { if (t.IsFaulted) return; if (IsDisposed) t.Result?.Dispose(); else { thumb = t.Result; Invalidate(); } }, ui);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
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
            using (var f = Theme.Ui(10f))
                Ux.Text(g, why ?? Path.GetFileName(path), f, new Rectangle((int)(12 * s), Height - (int)(52 * s), Width - (int)(24 * s), (int)(28 * s)), Theme.Sub, Ux.C);
        }
        protected override void Dispose(bool disposing) { if (disposing) thumb?.Dispose(); base.Dispose(disposing); }
    }
}
