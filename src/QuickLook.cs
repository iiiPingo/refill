using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // what quick look was opened on
    sealed class QuickLookRequest
    {
        public readonly List<string> Files = new List<string>();
        public int Index;
        public bool Compare, Converter;
        public string MadeFrom;                              // an upscale's new picture: the one it was made from, seen while the button is held
        public Func<string, bool> MayChange = p => true;    // asked for the shown file only: a big folder opens as fast as a small one
        public Func<string, string> Follow = p => p;        // where a file that was moved meanwhile (the sorter) is now
        public Action<string> Back;                         // closed: the page it was opened from, on this file
        public bool Straight;                               // opened in the editor; leaving that closes it
        public ILookHost Host;                              // what the picture editor asks the window for
        public LookEditState Edit;                          // an edit in progress
        public VideoEditState Video;                        // and of a video or GIF
        public void EndEdit() { var e = Edit; Edit = null; e?.Dispose(); var v = Video; Video = null; v?.Dispose(); }
        public Func<string, Bitmap> Thumb = p => null;      // the Gallery's own small preview (a copy), shown until the full one is there
    }

    // Quick look: a pane of glass over the window with one file on it (the arrows walk the list) or two side by side.
    // Space, Esc or a click beside it closes it. It only reads, off the window's thread, and holds no file open afterwards;
    // Rename, Move, Delete and Convert are done by the window, where Undo, History and the converter are.
    sealed partial class QuickLookView : Control, IGlassy, IGlassOver, ICovers
    {
        bool ICovers.Covers => true;
        readonly QuickLookRequest req;
        readonly ConvertOptions cv;
        readonly Action<string, string, string> act;   // verb, argument, path
        readonly float s;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        readonly List<PlayerAction> actions = new List<PlayerAction>();
        readonly FlatBtn shut;
        readonly Font fTitle, fInfo;
        CancellationTokenSource viewing = new CancellationTokenSource();
        string name = "", info = "", facts = "", said;
        Rectangle panel, body;
        readonly Stopwatch since = Stopwatch.StartNew();
        public event Action Closed;

        int S(float v) => (int)Math.Round(v * s);
        int index;
        public QuickLookRequest Request => req;
        public string Current => req.Files.Count == 0 ? "" : req.Files[index];
        // the sorter may have moved it while it was open
        void Follow()
        {
            try
            {
                if (File.Exists(Current)) return;
                string now = req.Follow(Current);
                if (!string.IsNullOrEmpty(now) && File.Exists(now)) { req.Files[index] = now; if (!Comparing) name = Path.GetFileName(now); }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        public bool Alone;         // the only thing in a window of its own: that window is the pane
        bool Comparing => req.Compare && req.Files.Count >= 2;
        bool Playing => !Comparing && GalleryItem.IsPlayable(Current) && !(Views.FirstOrDefault() is LookCard);
        bool CanChange { get { try { return req.MayChange(Current); } catch (Exception hid) { Log.Hidden(hid); return false; } } }
        IEnumerable<Control> Views => Controls.Cast<Control>().Where(c => !(c is FlatBtn));

        // tests
        public IEnumerable<string> ButtonsForTest => actions.Select(a => a.Name);
        public VideoPlayer PlayerForTest => Views.OfType<VideoPlayer>().FirstOrDefault();
        public List<Control> ViewsForTest => Views.Reverse().ToList();
        public Rectangle PanelForTest => panel;
        public string NameForTest => name;
        public string InfoForTest => said ?? info;
        public IEnumerable<Rectangle> RectsForTest => buttons.Where(b => b.Visible).Select(b => b.Bounds);

        public QuickLookView(QuickLookRequest req, ConvertOptions cv, float scale, Action<string, string, string> act)
        {
            this.req = req; this.cv = cv; this.act = act; s = scale;
            index = req.Index = Math.Max(0, Math.Min(req.Index, req.Files.Count - 1));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Card; ForeColor = Theme.Text;
            AccessibleName = "Quick look";
            fTitle = Theme.UiSemi(11.5f); fInfo = Theme.Body(9f);
            shut = new FlatBtn("\u00D7", s) { TakesFocus = false, BackColor = BackColor, Size = new Size(S(32), S(32)), AccessibleName = "Close" };
            shut.Click += (o, e) => { if (video != null) video.Leave(); else if (Editing) edit.Leave(); else Close(); };
            Controls.Add(shut);
        }

        void Later(Action a) { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { if (!IsDisposed) a(); })); }

        public void Open()
        {
            if (req.Edit != null || req.Video != null) { ShowEdit(); return; }
            if (req.Straight && MayEdit(Current) && File.Exists(Current) && !FileOps.OnlineOnly(Current)) { StartEdit(); return; }
            req.Straight = false;
            ShowFile(); Focus();
        }

        // may be called from inside one of its own clicks, so the window takes it down a moment later
        public void Close()
        {
            Stop();
            Closed?.Invoke();
        }

        // lets go of every file, at once
        void Stop()
        {
            viewing.Cancel();
            foreach (var c in Views.ToList())
            {
                if (c is VideoPlayer v) try { v.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
                Controls.Remove(c);
                c.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Stop(); holdWait?.Dispose(); fTitle.Dispose(); fInfo.Dispose(); }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ the file
        void ShowFile()
        {
            Stop();
            var stop = viewing = new CancellationTokenSource();
            req.Index = index;
            said = null; actions.Clear();
            if (!Comparing) Follow();
            string path = Current;
            bool there = File.Exists(path), here = there && !FileOps.OnlineOnly(path);   // an online-only one isn't fetched just to look at it
            edit = null; video = null;
            if (Comparing) name = Path.GetFileName(req.Files[0]) + "   and   " + Path.GetFileName(req.Files[1]);
            else if (!there) name = Path.GetFileName(path);
            else
            {
                name = Path.GetFileName(path);
                // the same names in the same order as the right-click menu
                Act(FileMenu.OpenName, FileMenu.OpenGlyph, () => Send("open"));
                Act(FileMenu.CopyName, Glyphs.Copy, CopyFile);
                bool can = CanChange;
                if (can)
                {
                    Act(FileMenu.CutName, FileMenu.CutGlyph, CutFile);
                    Act(FileMenu.RenameName, FileMenu.RenameGlyph, () => Send("rename"));
                }
                Act(FileMenu.DeleteName, Glyphs.Recycle, () => Send("delete"));   // a look-only folder: Refill says how to allow it
                if (req.Converter && here && Formats.CanConvert(path)) Act("Convert to", Glyphs.Convert, ConvertMenu);
                if (can) Act("Move to", Glyphs.Move, () => Send("move"));
                if (there)
                {
                    var star = new PlayerAction { Name = Stars.Is(path) ? "Unstar" : "Star", Glyph = "\uE734" };
                    var of = path;
                    star.Run = () => { try { bool on = star.Name == "Star"; Stars.Set(new[] { of }, on); star.Name = on ? "Unstar" : "Star"; Dress(); Arrange(); } catch (Exception ex) { Log.Crash(ex); } };
                    actions.Add(star);
                }
                if (here && GalleryItem.IsPicture(path)) Act("Copy text", null, CopyText);
                if (req.Host != null && here && MayEdit(path)) Act("Edit", VideoGlyphs.Edit, StartEdit);
            }
            Dress();
            facts = ""; Tell();
            ReadFacts(stop.Token);
            foreach (var p in Comparing ? req.Files.Take(2).ToArray() : new[] { path }) { var v = View(p, stop.Token); Controls.Add(v); v.SendToBack(); }
            Arrange();
            foreach (var v in Views.ToList()) Start(v);
            Invalidate();
            read = null;
            var seen = Comparing ? null : Views.OfType<LookPicture>().FirstOrDefault();
            // a picture he stays on has its words read, so they can be picked straight off it
            if (seen != null && here && !LookIo.Moves(path) && ReadAfter > 0)
                Task.Delay(ReadAfter, stop.Token).ContinueWith(t => { if (!t.IsCanceled && !IsDisposed && !seen.IsDisposed && seen.HasPicture) ReadWords(); }, UiTasks.Here);
        }
        public static int ReadAfter = 900;   // ms (tests: 0 = only when asked)

        Task<OcrPage> read;   // the words on the picture shown, asked for once
        Task<OcrPage> ReadWords()
        {
            if (read != null && !read.IsFaulted && !read.IsCanceled) return read;
            string path = Current; var ct = viewing.Token;
            var mine = read = Task.Run(() => WordsOn(path, ct));
            mine.ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Write("quick look words: " + t.Exception.GetBaseException().Message); return; }
                if (t.IsCanceled || IsDisposed || ct.IsCancellationRequested) return;
                var pic = Views.OfType<LookPicture>().FirstOrDefault();
                if (pic == null || Comparing) return;
                pic.Words.Put(0, t.Result); Tell();
            }, UiTasks.Here);
            return mine;
        }

        // read from a copy: the file itself stays free to be renamed or moved meanwhile
        OcrPage WordsOn(string path, CancellationToken ct)
        {
            string copy = Path.Combine(Path.GetTempPath(), "Refill-words-" + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(path));
            try
            {
                using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (from.Length > 100L << 20) throw new ConvertError("This picture is too big to read words from.");
                    using (var to = File.Create(copy)) from.CopyTo(to);
                }
                ct.ThrowIfCancellationRequested();
                return Ocr.Read(copy, cv.UseTesseract ? Eng.Tesseract : Eng.BuiltIn, cv.OcrLang, ct);
            }
            finally { try { File.Delete(copy); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // the zoom or the picked words changed
        void Shifted()
        {
            string words = Picked;
            said = words == null ? null : (words.Length == 1 ? "1 letter" : words.Length + " letters") + " picked · Ctrl+C copies them";
            Tell();
        }
        string Picked => Views.OfType<ILookMore>().Select(v => v.Picked).FirstOrDefault(p => !string.IsNullOrEmpty(p));
        void CopyPicked(string text)
        {
            try { Clipboard.SetText(text); Say("Copied the text"); }
            catch (Exception ex) { Log.Crash(ex); Say("Couldn't put it on the clipboard."); }
        }

        void Start(Control c)
        {
            if (c is VideoPlayer v) v.Start();
            else (c as ILook)?.Begin();
        }

        // size and date, read off the window's thread: a sleeping drive never holds it up
        void ReadFacts(CancellationToken ct)
        {
            var files = Comparing ? req.Files.Take(2).ToArray() : new[] { Current };
            var ui = UiTasks.Here;
            Task.Run(() => string.Join("      |      ", files.Select(Facts)))
                .ContinueWith(t => { if (IsDisposed || ct.IsCancellationRequested || t.IsFaulted) return; facts = t.Result; Tell(); }, ui);
        }

        static string Facts(string path)
        {
            try
            {
                var f = new FileInfo(path);
                if (!f.Exists) return "Not there any more";
                return Cleanup.Size(f.Length) + " · " + f.LastWriteTime.ToString("d MMM yyyy, HH:mm");
            }
            catch (Exception hid) { Log.Hidden(hid); return ""; }
        }

        void Tell()
        {
            if (video != null) { info = video.Info; said = null; Invalidate(); return; }
            if (Editing) { info = edit.Info; said = edit.State.Said; Invalidate(); return; }
            var parts = new List<string>();
            var pic = Comparing ? null : Views.OfType<LookPicture>().FirstOrDefault();
            if (pic != null && !pic.Full.IsEmpty) parts.Add(pic.Full.Width + " × " + pic.Full.Height);
            if (facts.Length > 0) parts.Add(facts);
            string near = string.Join(" / ", Views.OfType<ILookMore>().Select(v => v.ZoomText).Where(z => z.Length > 0).Distinct());
            if (near.Length > 0) parts.Add(near);
            if (pic?.MadeFrom != null) parts.Add("hold the picture to see the original");
            else if (!Comparing && Views.Any(v => v is LookText || v is LookPages)) parts.Add("Ctrl + scroll to zoom · drag over words to copy them");
            else if (pic != null && pic.Words.Any) parts.Add("drag over words to copy them");
            if (!Comparing && req.Files.Count > 1) parts.Add(index + 1 + " of " + req.Files.Count);
            info = string.Join(" · ", parts);
            Invalidate();
        }

        public void Say(string text) { said = text; if (Playing) PlayerForTest?.Flash(text.StartsWith("Cut") ? "Cut" : text.StartsWith("Copied") ? "Copied" : text); Invalidate(); }

        // one file action: a button under the file, or an icon on the player's bar when the file plays
        void Act(string text, string glyph, Action click) =>
            actions.Add(new PlayerAction { Name = text, Glyph = glyph, Run = () => { try { click(); } catch (Exception ex) { Log.Crash(ex); } } });

        // the row of buttons: kept as it is while the arrows walk files with the same actions
        void Dress()
        {
            var want = Playing || Editing ? new List<PlayerAction>() : actions;
            if (want.Select(a => a.Name).SequenceEqual(buttons.Select(b => b.Text))) return;
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            foreach (var a in want)
            {
                string named = a.Name;
                var b = new FlatBtn(named, s, buttons.Count == 0) { TakesFocus = false, BackColor = BackColor };
                b.Width = Ux.Wide(named, b.Font, TextFormatFlags.Default) + S(28);
                b.Click += (o, e) => actions.FirstOrDefault(x => x.Name == named)?.Run();
                buttons.Add(b);
                Controls.Add(b);
            }
        }

        // the pane keeps its size whatever is on it, so the buttons stay under the mouse from file to file
        void Arrange()
        {
            if (Width < 2 || Height < 2) return;
            int side = Alone ? 0 : S(Width < S(1200) ? 18 : 30), pad = S(18);
            panel = Rectangle.Inflate(ClientRectangle, -side, -Math.Min(side, S(22)));
            shut.Location = new Point(panel.Right - S(14) - shut.Width, panel.Y + S(14));
            if (video != null) shut.Left = panel.Right - S(20) - shut.Width + shut.Inset + 1;   // the video editor's right line
            int inner = panel.Width - 2 * pad, foot = panel.Bottom - S(16);
            if (buttons.Count > 0)
            {
                // centred rows, as many as it takes
                int gap = S(8), h = buttons[0].Height;
                var rows = new List<List<FlatBtn>> { new List<FlatBtn>() }; int w = 0;
                foreach (var b in buttons)
                {
                    if (w > 0 && w + gap + b.Width > inner) { rows.Add(new List<FlatBtn>()); w = 0; }
                    rows[rows.Count - 1].Add(b); w += (w > 0 ? gap : 0) + b.Width;
                }
                foot -= rows.Count * h + (rows.Count - 1) * S(4);
                int y = foot;
                foreach (var row in rows)
                {
                    int x = panel.X + (panel.Width - row.Sum(b => b.Width) - gap * (row.Count - 1)) / 2;
                    foreach (var b in row) { b.Location = new Point(x, y); x += b.Width + gap; }
                    y += h + S(4);
                }
                foot -= S(12);
            }
            int top = panel.Y + S(62);
            body = new Rectangle(panel.X + pad, top, Math.Max(1, inner), Math.Max(1, foot - top));
            var views = ViewsForTest;
            if (Editing) (video ?? (Control)edit).Bounds = body = Rectangle.FromLTRB(panel.X + S(10), top, panel.Right - S(10), panel.Bottom - S(12));
            else if (views.Count == 1) views[0].Bounds = body;
            else if (views.Count == 2)
            {
                int w = (body.Width - S(14)) / 2;
                views[0].Bounds = new Rectangle(body.X, body.Y, w, body.Height);
                views[1].Bounds = new Rectangle(body.Right - w, body.Y, w, body.Height);
            }
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            // in a window of its own the head moves that window
            if (Alone && m.Msg == 0x84) { long l = m.LParam.ToInt64(); if (PointToClient(new Point(unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff)))).Y < S(56)) { m.Result = (IntPtr)(-1); return; } }
            base.WndProc(ref m);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (shut != null) Arrange(); }

        // ------------------------------------------------------------ how it looks
        Rectangle NameBox => new Rectangle(panel.X + S(20), panel.Y + S(11), Math.Max(1, shut.Left - S(12) - panel.X - S(20)), S(24));
        Rectangle InfoBox => new Rectangle(NameBox.X, panel.Y + S(35), NameBox.Width, S(18));

        void IGlassy.Compose(GlassPen p)
        {
            if (Alone)
            {
                p.Text(name, fTitle, NameBox, Theme.Text, Ux.L);
                p.Text(said ?? info, fInfo, InfoBox, Theme.Sub, Ux.L);
                return;
            }
            float open = Math.Max(.02f, Math.Min(1, p.Glide(1, 1, 34, 1, .25f))), rad = S(24);
            p.A *= open;
            p.At = GlassPen.Chrome;     // over the page and the side menu
            p.Shadow(panel, rad, S(10), S(14), .5f);
            p.At = GlassPen.Top;        // the pane bends what is under it; the file and the buttons lie on it
            p.Pane(panel, rad);
            p.Fill(panel, rad, Kit.Alpha(Kit.Rgb(0x101012), .42));   // calm enough for a picture and grey words
            p.Text(name, fTitle, NameBox, Theme.Text, Ux.L);
            p.Text(said ?? info, fInfo, InfoBox, Theme.Sub, Ux.L);
        }

        // without the glass
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Alone ? BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!Alone) Theme.Tile(g, panel, Theme.Card, S(16), s);
            Ux.Text(g, name, fTitle, NameBox, Theme.Text, Ux.L);
            Ux.Text(g, said ?? info, fInfo, InfoBox, Theme.Sub, Ux.L);
        }

        // ------------------------------------------------------------ mouse and keys
        // held on the picture: what it was made from, in the same frame
        System.Windows.Forms.Timer holdWait; LookPicture holding;
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || Editing) return;
            var on = PictureAt(e.Location);
            if (on != null)
            {
                var at = new Point(e.X - on.Left, e.Y - on.Top);
                if (e.Clicks == 2)
                {
                    LetGo();
                    if (on.OverWord(at)) on.PickWord(at); else foreach (var v in Views.OfType<LookPicture>()) v.Toggle(at);
                    return;
                }
                if (on.BeginPick(at)) { picking = on; return; }
                if (on.Zoomed) { moving = true; last = pressedAt = e.Location; }
            }
            var pic = Views.OfType<LookPicture>().FirstOrDefault(x => x.MadeFrom != null && x.Over(new Point(e.X - x.Left, e.Y - x.Top)));
            if (pic == null) return;
            holding = pic;
            if (holdWait == null) { holdWait = new System.Windows.Forms.Timer { Interval = 120 }; holdWait.Tick += (o, a) => { holdWait.Stop(); if (holding != null && !holding.IsDisposed) holding.Peek(true); }; }
            holdWait.Stop(); holdWait.Start();
        }
        LookPicture picking; bool moving; Point last, pressedAt;
        LookPicture PictureAt(Point p) => Views.OfType<LookPicture>().FirstOrDefault(v => v.HasPicture && v.Bounds.Contains(p));
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Editing) return;
            if (picking != null && !picking.IsDisposed) { picking.Pick(new Point(e.X - picking.Left, e.Y - picking.Top)); return; }
            if (moving)
            {
                if (holding != null && Math.Abs(e.X - pressedAt.X) + Math.Abs(e.Y - pressedAt.Y) > S(4)) Unhold();   // a drag moves it, holding still shows the original
                if (holding == null) foreach (var v in Views.OfType<LookPicture>()) v.Move(e.X - last.X, e.Y - last.Y);
                last = e.Location; return;
            }
            var pic = PictureAt(e.Location);
            var want = pic == null ? Cursors.Default : pic.OverWord(new Point(e.X - pic.Left, e.Y - pic.Top)) ? Cursors.IBeam : pic.Zoomed ? Cursors.SizeAll : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); LetGo(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) LetGo(); }
        void LetGo() { picking = null; moving = false; Unhold(); }
        void Unhold()
        {
            holdWait?.Stop();
            if (holding != null && !holding.IsDisposed) holding.Peek(false);
            holding = null;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left && !panel.Contains(e.Location) && !Editing) Close();   // a stray click never ends an edit
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs h) h.Handled = true;   // never the page underneath
            bool ctrl = (ModifierKeys & Keys.Control) != 0;
            if (ctrl) WheelAt(e.Location, e.Delta, true); else if (!Editing) WheelAt(e.Location, e.Delta, false);
        }
        // Ctrl + wheel, handed over by the window: the picture in the editor or on show. A playing video has nothing to zoom
        public void CtrlWheel(Point screen, int delta) => WheelAt(PointToClient(screen), delta, true);
        void WheelAt(Point p, int delta, bool ctrl)
        {
            if (Editing) { if (edit != null) edit.ZoomWheel(delta, edit.PointToClient(PointToScreen(p))); return; }
            if (ctrl && Playing) return;
            var over = Views.FirstOrDefault(v => v.Bounds.Contains(p)) ?? Views.FirstOrDefault();
            if (over == null) return;
            var at = new Point(p.X - over.Left, p.Y - over.Top);
            foreach (var v in Views.OfType<ILook>()) v.Wheel(delta, at, ctrl);   // two side by side come closer together
        }

        // the window sends every key here first while this is open. False: it goes on to the text box or list that has the focus
        public bool HandleKey(Keys k, bool held)
        {
            if (video != null) return video.HandleKey(k, held);
            if (Editing) return edit.HandleKey(k, held);
            Handle(k, held); return true;
        }
        void Handle(Keys k, bool held)
        {
            if (k == Keys.Escape && !held && Picked != null) { foreach (var v in Views.OfType<ILookMore>()) v.PickNone(); return; }
            if (k == Keys.Space || k == Keys.Escape) { if (!held) Close(); return; }   // the Space that opened it, still down, doesn't close it
            if (k == (Keys.Control | Keys.C)) { if (Picked is string words) CopyPicked(words); else CopyFile(); return; }
            int near = 0; bool zoom = true;
            switch (k & ~(Keys.Control | Keys.Shift)) { case Keys.Oemplus: case Keys.Add: near = 1; break; case Keys.OemMinus: case Keys.Subtract: near = -1; break; case Keys.D0: case Keys.NumPad0: zoom = (k & Keys.Control) != 0; break; default: zoom = false; break; }
            if (zoom && !Playing) { foreach (var v in Views.OfType<ILookMore>()) v.Zoom(near); return; }
            if (Comparing) return;
            var player = PlayerForTest;
            switch (k)
            {
                case Keys.Left: Step(-1); return;
                case Keys.Right: Step(1); return;
                case Keys.Enter: if (!held) Send("open"); return;
                case Keys.F2: if (CanChange && File.Exists(Current)) Send("rename"); return;
                case Keys.E: if (!held && req.Host != null) StartEdit(); return;
                case Keys.Delete: Send("delete"); return;
                case Keys.Control | Keys.A: PickEverything(); return;
                case Keys.Control | Keys.X: if (CanChange) CutFile(); return;
                case Keys.K: case Keys.M: if (!held) player?.HandleKey(k); return;
            }
            if (player != null) { if (k == Keys.Up || k == Keys.Down || k == Keys.Home) player.HandleKey(k); return; }
            foreach (var v in Views.OfType<ILook>()) v.Key(k);
        }

        public void Step(int by)
        {
            if (Comparing || req.Files.Count < 2) return;
            index = (index + by + req.Files.Count) % req.Files.Count;
            ShowFile();
        }

        // ------------------------------------------------------------ the actions
        void Send(string verb, string arg = "")
        {
            Follow();
            string path = Current;
            Close();   // the file is free before anything is done to it
            act(verb, arg, path);
        }

        void CopyFile() { if (FileActions.ToClipboard(Comparing ? req.Files.Take(2).ToArray() : new[] { Current }, false)) Say(Comparing ? "Copied both files" : "Copied the file"); }
        void CutFile() { if (FileActions.ToClipboard(new[] { Current }, true)) Say("Cut. Paste it where it should go."); }

        void ConvertMenu()
        {
            var m = Menus.Make(s);
            string ext = Formats.Ext(Current);
            m.Head("Convert to", s);
            foreach (var t in Formats.Ordered(ext).Take(8)) { var target = t; m.Item(Formats.TargetLabel(target, ext), () => Send("convert", target), s); }
            m.Pop();
        }

        // Ctrl+A: on a picture whose words weren't read yet, once they are
        void PickEverything()
        {
            foreach (var v in Views.OfType<ILookMore>()) if (v.PickAll()) return;
            if (!(Views.FirstOrDefault() is LookPicture pic)) return;
            Say("Reading the text…");
            ReadWords().ContinueWith(t => { if (IsDisposed || pic.IsDisposed) return; if (t.Status != TaskStatus.RanToCompletion || !pic.PickAll()) Say("No text found in this picture."); }, UiTasks.Here);
        }

        // the words picked on it, or all of them
        void CopyText()
        {
            if (Picked is string some) { CopyPicked(some); return; }
            Say("Reading the text…");
            var ct = viewing.Token;
            var ui = UiTasks.Here;
            ReadWords().ContinueWith(p => p.GetAwaiter().GetResult().Text, TaskScheduler.Default)
                .ContinueWith(t =>
                {
                    if (IsDisposed || ct.IsCancellationRequested) return;
                    if (t.IsFaulted) { Say(t.Exception.GetBaseException().Message); return; }
                    if (string.IsNullOrWhiteSpace(t.Result)) { Say("No text found in this picture."); return; }
                    try { Clipboard.SetText(t.Result); Say("Copied the text from the picture"); }
                    catch (Exception ex) { Log.Crash(ex); Say("Couldn't put it on the clipboard."); }
                }, ui);
        }

        // ------------------------------------------------------------ one view per kind of file
        internal static readonly HashSet<string> TextEndings = new HashSet<string> { "txt", "md", "markdown", "log", "nfo", "csv", "tsv", "json", "xml", "html", "htm", "css", "js", "ts", "jsx", "tsx", "py", "java", "cs", "c", "cpp", "h", "hpp", "rs", "go", "rb", "php", "sh", "bat", "cmd", "ps1", "ini", "cfg", "yml", "yaml", "toml", "sql", "srt", "vtt", "ass", "tex", "kt", "swift", "m", "r", "asm", "s", "v", "vhd", "svg" };

        // has something of its own to show (a click in the Gallery comes here then; anything else opens as before)
        public static bool CanShow(string path)
        {
            if (GalleryItem.IsPlayable(path) || !File.Exists(path) || FileOps.OnlineOnly(path)) return false;
            string ext = Formats.Ext(path);
            if (ext == "svg") return false;
            return ext == "pdf" || ext == "ttf" || ext == "otf" || GalleryItem.IsPicture(path) || Unpack.IsArchive(path) || TextEndings.Contains(ext);
        }

        Control View(string path, CancellationToken ct)
        {
            string ext = Formats.Ext(path), why0 = !File.Exists(path) ? "It isn't there any more." : FileOps.OnlineOnly(path) ? "It's only online. Open downloads it." : null;
            if (why0 != null) return new LookCard(s, path, why0, ct) { BackColor = BackColor };
            Control Dressed(Control c) { c.BackColor = BackColor; return c; }
            if (GalleryItem.IsPlayable(path) && !Comparing)
            {
                var v = new VideoPlayer(path, s) { Bare = true };
                v.Closed += () => Later(Close);
                v.OpenOutside += p => Later(() => Send("open"));
                v.Actions.AddRange(actions);
                return Dressed(v);
            }
            Control made;
            if (ext == "pdf") made = new LookPages(s, path, req.Thumb(path), ct);
            else if (GalleryItem.IsPicture(path) && ext != "svg")
            {
                var pic = new LookPicture(s, path, req.Thumb(path), since, ct);
                pic.Known += Tell;
                if (req.MadeFrom != null && File.Exists(req.MadeFrom)) pic.MadeFrom = req.MadeFrom;
                made = pic;
            }
            else if (ext == "ttf" || ext == "otf") made = new LookFont(s, path, ct);
            else if (Unpack.IsArchive(path)) made = new LookText(s, () => Listing(path), false, ct);
            else if (TextEndings.Contains(ext)) made = new LookText(s, () => ReadStart(path), true, ct);
            else made = new LookCard(s, path, null, ct);
            if (made is LookCard card) card.IsText += () => Swap(card, new LookText(s, () => ReadStart(path), true, ct));
            if (made is LookPages book && !Comparing) book.Reader = ReadAfter > 0 ? (f, stopped) => Ocr.Read(f, cv.UseTesseract ? Eng.Tesseract : Eng.BuiltIn, cv.OcrLang, stopped) : (Func<string, CancellationToken, OcrPage>)null;
            if (made is ILookMore more) more.Changed += Shifted;
            if (made is LookPicture lp) lp.NoOriginal += () => Say("The original isn't there any more.");
            if (made is ILook look) look.Failed += why => Swap(made, new LookCard(s, path, why, ct));
            return Dressed(made);
        }

        // a view that couldn't show its file makes room for one that can say so
        void Swap(Control old, Control with)
        {
            if (IsDisposed || old.IsDisposed || old.Parent != this) { with.Dispose(); return; }
            with.BackColor = BackColor; with.Bounds = old.Bounds;
            if (with is ILookMore more) more.Changed += Shifted;
            int at = Controls.GetChildIndex(old);
            Controls.Add(with); Controls.SetChildIndex(with, at);
            Controls.Remove(old); old.Dispose();
            Start(with); Invalidate();
        }

        static string Listing(string path)
        {
            var files = Unpack.Peek(path, out var error);
            if (error != null) return error;
            var sb = new StringBuilder();
            sb.AppendLine(files.Count == 1 ? "1 file inside" : files.Count + " files inside").AppendLine();
            foreach (var f in files.Take(3000)) sb.AppendLine(f.name + (f.size >= 0 ? "    " + Fmt.Bytes(f.size) : ""));
            if (files.Count > 3000) sb.AppendLine("and " + (files.Count - 3000) + " more");
            return sb.ToString();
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
    }
}
