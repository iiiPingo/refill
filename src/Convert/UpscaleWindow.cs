using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // "Upscale": the rows in a picture's menu and in the editor
    static class UpscaleMenu
    {
        static readonly string[] Kinds = { "jpg", "jpeg", "jfif", "png", "bmp", "tif", "tiff", "webp", "heic", "heif", "avif" };
        public static bool Can(string path) => Kinds.Contains(Formats.Ext(path)) && File.Exists(path);

        // the sizes, then the style: pressing a style only moves the tick, the menu stays. Nothing is remembered
        public static void Fill(ToolStrip d, float s, IList<Size> sizes, Action<UpSize, UpStyle> go)
        {
            var style = UpStyle.Auto;
            foreach (UpSize z in Enum.GetValues(typeof(UpSize)))
            {
                var size = z; string why = null;
                if (sizes.Count > 0 && sizes.All(x => Upscale.WhyNot(x, size) != null)) why = Upscale.WhyNot(sizes[0], size);
                string note = why == null ? "" : why == Upscale.TooBig ? "  (too big)" : why.Contains("already") ? "  (already that big)" : why.Contains("small") ? "  (too small)" : "";
                var it = d.Item(Upscale.Label(size) + note, () => go(size, style), s);
                it.Enabled = why == null; it.ToolTipText = why;
            }
            d.Sep(s);
            d.Head("Style", s);
            var rows = new List<ToolStripMenuItem>();
            foreach (UpStyle y in Enum.GetValues(typeof(UpStyle)))
            {
                var one = y; ToolStripMenuItem it = null;
                it = d.Item(y.ToString(), () => { style = one; foreach (var r in rows) r.ForeColor = r == it ? Theme.Accent : Theme.Text; }, s, y == UpStyle.Auto);
                it.Tag = KitMenu.Stays;
                rows.Add(it);
            }
        }

        public static Size SizeOf(string path)
        {
            return ImageProbe.Size(path);
        }
    }

    partial class MainWindow
    {
        void UpscaleSub(ToolStripDropDown m, List<string> paths)
        {
            if (paths.Count == 0 || !st.Cv.On || !paths.All(UpscaleMenu.Can)) return;
            // one or a few are measured first, so a size that can't be done says so in the menu
            var sizes = paths.Count > 6 || paths.Any(FileOps.OnlineOnly) ? new List<Size>() : paths.Select(UpscaleMenu.SizeOf).Where(z => z.Width > 0).ToList();
            UpscaleMenu.Fill(m.Sub("Upscale", s).DropDown, s, sizes, (z, y) => UpscaleHere(paths, z, y));
        }

        // he picked it himself, so a folder Refill only shows is fine too (null: go ahead)
        internal string UpscaleRefusal(string dir) => Ops.MayPutInto(dir, out var why) ? null : why;

        void UpscaleHere(List<string> paths, UpSize z, UpStyle y)
        {
            UpscaleWindow.Start(this, paths, z, y, s, new UpscaleWindow.Links
            {
                MayPut = UpscaleRefusal,
                Made = files => { var r = Ops.Created(files); if (!IsDisposed) { RefreshGallery(); BigChanged(); } return r.Batch; },
                Undo = batch => FileJobHere("Undo", c => Ops.Undo(batch), r => Told(r, "Undid: upscale", "Couldn't undo it", "Redo", RedoJob)),
                Compare = (a, b) => { if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); var req = NewLook(); req.Files.Add(b); req.MadeFrom = a; StartLook(req, false); },
                Show = ShowInFolder,
            });
        }
    }

    // How the upscaling goes: a small window, so Refill stays free. Esc or Cancel stops it at once and leaves nothing behind
    sealed class UpscaleWindow : Form, IScaled
    {
        public sealed class Links
        {
            public Func<string, string> MayPut; public Func<List<string>, string> Made; public Action<string> Undo; public Action<string, string> Compare; public Action<string> Show;
        }
        public static UpscaleWindow Current { get; private set; }
        public static bool Working => Current != null && Current.step == Step.Work;

        public static void Start(Form owner, List<string> paths, UpSize z, UpStyle y, float scale, Links links)
        {
            // one that is busy takes them in and does them next
            if (Current != null && Current.step == Step.Work) { lock (Current.jobs) foreach (var p in paths) Current.jobs.Add(new Job { Path = p, Size = z, Style = y }); Current.Tell(); Current.Activate(); return; }
            Current?.Close();
            var w = new UpscaleWindow(scale, links);
            foreach (var p in paths) w.jobs.Add(new Job { Path = p, Size = z, Style = y });
            Current = w;
            var on = owner != null && owner.Visible ? owner.Bounds : Screen.FromPoint(Cursor.Position).WorkingArea;
            var wa = Screen.FromRectangle(on).WorkingArea;
            w.Location = new Point(Math.Max(wa.X, Math.Min(wa.Right - w.Width, on.X + (on.Width - w.Width) / 2)), Math.Max(wa.Y, Math.Min(wa.Bottom - w.Height, on.Y + (on.Height - w.Height) / 2)));
            if (owner != null && owner.Visible) w.Show(owner); else w.Show();
            w.Go();
        }

        sealed class Job { public string Path, Made, Why; public UpSize Size; public UpStyle Style; }
        enum Step { Work, Done, Failed }
        readonly float s; public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly List<Job> jobs = new List<Job>();
        readonly Links links;
        readonly FlatBtn main, other;
        readonly Font fTitle, fSub, fSay;
        CancellationTokenSource stop;
        Step step; int at; double part; string say = "", batch; Stopwatch clock = new Stopwatch();
        public string SaysForTest => title + " / " + sub + " / " + say;
        public FlatBtn MainForTest => main; public FlatBtn OtherForTest => other; public void PressForTest(bool first) => Press(first); public double PartForTest => part;
        public bool WorkingForTest => step == Step.Work;
        string title = "", sub = "";

        UpscaleWindow(float scale, Links l)
        {
            s = scale; links = l;
            Text = "Upscale"; Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; KeyPreview = true; MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual; BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            fTitle = Theme.UiTitle(12.5f); fSub = Theme.Body(9.5f); fSay = Theme.Body(10f);
            Size = new Size(S(380), S(196));
            WindowRise.Ready(this);
            main = Add(true); other = Add(false);
            main.Click += (o, e) => Press(true); other.Click += (o, e) => Press(false);
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); } };
        }
        FlatBtn Add(bool primary) { var b = new FlatBtn("", s, primary) { Height = S(38), Visible = false }; Controls.Add(b); return b; }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; return cp; } }   // CS_DROPSHADOW
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); WindowRise.In(this, s, 10, 180); }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            stop?.Cancel();
            if (Current == this) Current = null;
            base.OnFormClosed(e);
        }
        protected override void Dispose(bool disposing) { if (disposing) { leave?.Dispose(); fTitle?.Dispose(); fSub?.Dispose(); fSay?.Dispose(); } base.Dispose(disposing); }

        // ------------------------------------------------------------ the work
        void Go()
        {
            step = Step.Work; part = 0; say = "Getting ready…"; at = Math.Max(0, jobs.FindIndex(j => j.Made == null));
            stop = new CancellationTokenSource(); var ct = stop.Token; var mine = stop;
            foreach (var j in jobs) j.Why = null;
            clock.Restart(); Tell();
            Action<Action> ui = a => { try { BeginInvoke((Action)(() => { if (!IsDisposed && stop == mine && !ct.IsCancellationRequested) a(); })); } catch (Exception hid) { Log.Hidden(hid); } };
            Task.Run(() =>
            {
                string all = null;
                try { UpscaleEngine.Get((text, f) => ui(() => { say = text; part = f; Invalidate(); }), ct); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { all = Upscale.Explain(ex); }
                for (int i = 0; all == null && !ct.IsCancellationRequested; i++)
                {
                    Job j; lock (jobs) j = i < jobs.Count ? jobs[i] : null;
                    if (j == null) break;
                    if (j.Made != null) continue;
                    int here = i;
                    ui(() => { at = here; part = 0; say = "Getting ready…"; clock.Restart(); Tell(); });
                    try
                    {
                        string dir = Path.GetDirectoryName(j.Path);
                        if (!File.Exists(j.Path)) j.Why = "The picture isn't there any more.";
                        else if (FileOps.OnlineOnly(j.Path)) j.Why = "The picture is only online. Open it once so it downloads, then try again.";
                        else if ((j.Why = links.MayPut?.Invoke(dir)) == null)
                            j.Made = Upscale.File_(j.Path, j.Size, j.Style, f => ui(() => { part = f; say = Left(f, clock); Invalidate(); }), ct);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { Log.Hidden(ex); j.Why = Upscale.Explain(ex); }
                }
                return all;
            // also when it was closed meanwhile: what was finished before stays, and can be undone
            }).ContinueWith(t => { if (stop == mine) End(t.IsFaulted ? Upscale.Explain(t.Exception) : t.Result, ct.IsCancellationRequested); }, UiTasks.Here);
        }

        public static string Left(double f, Stopwatch clock, string before = "")
        {
            string p = before + (int)(f * 100) + "%"; double t = clock.Elapsed.TotalSeconds;
            if (f < .06 || t < 6 || f >= .97) return f >= .97 ? "Saving…" : p;
            double left = t / f * (1 - f);
            return p + " · " + (left < 50 ? "less than a minute left" : left < 90 ? "about a minute left" : "about " + Math.Round(left / 60) + " minutes left");
        }

        void Keep()
        {
            var made = jobs.Where(j => j.Made != null).Select(j => j.Made).ToList();
            if (made.Count == 0 || batch != null) return;
            batch = links.Made?.Invoke(made);
        }

        void End(string all, bool stopped)
        {
            Keep();
            if (stopped || IsDisposed) return;
            var bad = jobs.Where(j => j.Made == null).ToList();
            foreach (var j in bad) j.Why = j.Why ?? all;
            step = bad.Count == 0 ? Step.Done : Step.Failed;
            Tell();
            if (step == Step.Done) Leave();
        }

        // Done: it goes by itself after a few seconds, never while the pointer is on it. A failure stays
        System.Windows.Forms.Timer leave; int left;
        public const int DoneMs = 6000;
        void Leave()
        {
            left = DoneMs;
            if (leave == null)
            {
                leave = new System.Windows.Forms.Timer { Interval = 500 };
                leave.Tick += (o, e) =>
                {
                    if (step != Step.Done) { leave.Stop(); return; }
                    if (Bounds.Contains(Cursor.Position)) left = DoneMs;
                    else if ((left -= leave.Interval) <= 0) { leave.Stop(); Close(); }
                };
            }
            leave.Start();
        }

        void Tell()
        {
            int n = jobs.Count; var now = jobs[Math.Min(at, n - 1)];
            int done = jobs.Count(j => j.Made != null); var bad = jobs.Where(j => j.Made == null).ToList();
            if (step == Step.Work)
            {
                title = now.Size == UpSize.Fit4K ? "Upscaling to 4K" : "Upscaling " + Upscale.Name(now.Size);
                sub = (n > 1 ? at + 1 + " of " + n + " · " : "") + Path.GetFileName(now.Path);
                Buttons(null, "Cancel");
            }
            else if (step == Step.Done)
            {
                title = n == 1 ? "Done" : "All " + n + " are done";
                sub = n == 1 ? Path.GetFileName(now.Made) : "";
                say = n == 1 ? "Saved beside the original." : "The bigger copies are beside the originals.";
                Buttons(n == 1 ? "Compare" : "Show in folder", "Undo");
            }
            else
            {
                title = n == 1 ? "Couldn't upscale it" : done == 0 ? "Couldn't upscale them" : done + " of " + n + " are done";
                sub = bad.Count == 1 ? Path.GetFileName(bad[0].Path) : bad.Count + " pictures were left out";
                say = bad[0].Why ?? "Refill couldn't upscale that picture.";
                Buttons("Try again", "Close");
            }
            Invalidate();
        }

        void Buttons(string first, string second)
        {
            main.Visible = first != null; main.Text = first ?? ""; other.Text = second;
            other.Visible = true;
            int y = ClientSize.Height - S(20) - S(38), w = ClientSize.Width - 2 * S(Pad), half = (w - S(10)) / 2;
            main.SetBounds(S(Pad), y, half, S(38)); other.SetBounds(first == null ? S(Pad) : S(Pad) + half + S(10), y, first == null ? w : half, S(38));
            main.Invalidate(); other.Invalidate();
            (first != null ? main : other).Focus();
        }

        void Press(bool first)
        {
            try
            {
                if (step == Step.Work) { Close(); return; }
                if (step == Step.Failed) { if (first) Again(); else Close(); return; }
                var j = jobs[0]; string b = batch;
                Close();
                if (!first) links.Undo?.Invoke(b);
                else if (jobs.Count == 1) links.Compare?.Invoke(j.Path, j.Made);
                else links.Show?.Invoke(j.Made);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
        // only the ones that didn't work. The finished ones have their own Undo in History by now
        void Again() { jobs.RemoveAll(j => j.Made != null); batch = null; at = 0; Go(); }

        // ------------------------------------------------------------ what it looks like
        const int Pad = 24;
        Rectangle CloseBox => new Rectangle(ClientSize.Width - S(14) - S(30), S(14), S(30), S(30));
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; int w = ClientSize.Width - 2 * S(Pad);
            if (w <= 0 || ClientSize.Height <= 0) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Ux.Text(g, title, fTitle, new Rectangle(S(Pad), S(18), CloseBox.X - S(8) - S(Pad), S(28)), Theme.Text, Ux.L | TextFormatFlags.EndEllipsis);
            Ux.Text(g, sub, fSub, new Rectangle(S(Pad), S(47), w, S(20)), Theme.Sub, Ux.L | TextFormatFlags.EndEllipsis);
            RoundButton.Draw(g, CloseBox, "\uE711", s, 1, closeHover, closeHover && pressed);
            if (step == Step.Work)
            {
                var bar = new RectangleF(S(Pad), S(84), w, S(6));
                Theme.Fill(g, bar, Theme.Raised, bar.Height / 2);
                if (part > 0) Theme.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, (float)(bar.Width * Math.Min(1, part))), bar.Height), Theme.Accent, bar.Height / 2);
                Ux.Text(g, say, fSub, new Rectangle(S(Pad), S(98), w, S(20)), Theme.Sub, Ux.L | TextFormatFlags.EndEllipsis);
                return;
            }
            Ux.Text(g, say, fSay, new Rectangle(S(Pad), S(76), w, S(56)), Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        // moved by any empty part, closed by its cross
        bool closeHover, pressed;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { long l = m.LParam.ToInt64(); var p = PointToClient(new Point(unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff)))); m.Result = (IntPtr)(CloseBox.Contains(p) ? 1 : 2); return; }
            base.WndProc(ref m);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); bool h = CloseBox.Contains(e.Location); if (h != closeHover) { closeHover = h; Invalidate(CloseBox); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (closeHover) { closeHover = false; Invalidate(CloseBox); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && closeHover) { pressed = true; Invalidate(CloseBox); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); bool go = pressed && CloseBox.Contains(e.Location); pressed = false; if (go) Close(); else Invalidate(CloseBox); }
    }

    // the engine pack, fetched the first time it is needed. One download, however many ask for it
    static class UpscaleEngine
    {
        static readonly SemaphoreSlim one = new SemaphoreSlim(1);
        public static Func<Action<string>, CancellationToken, string> InstallForTest;

        public static void Get(Action<string, double> say, CancellationToken ct)
        {
            if (InstallForTest == null && Upscale.Ready) return;
            one.Wait(ct);
            try
            {
                if (InstallForTest == null && Upscale.Ready) return;
                say("Getting the upscaler, only this once (" + Upscale.Pack.SizeMB + " MB)", 0);
                Action<string> tell = text =>
                {
                    var m = Regex.Match(text, @"(\d+)%");
                    if (m.Success) { double f = int.Parse(m.Groups[1].Value) / 100.0; say("Getting the upscaler, only this once · " + m.Value + " of " + Upscale.Pack.SizeMB + " MB", f); }
                    else say("Unpacking the upscaler…", 1);
                };
                string err = InstallForTest != null ? InstallForTest(tell, ct) : EnginePacks.Install(Upscale.Pack, tell, ct);
                ct.ThrowIfCancellationRequested();
                if (err == null) return;
                Log.Write("upscale: " + err);
                throw new ConvertError(err.Contains("didn't match") ? "The upscaler's download came out damaged, so Refill didn't use it. Try again."
                    : err.Contains("in use") ? err : err.Contains("Couldn't unpack") || err.IndexOf("disk", StringComparison.OrdinalIgnoreCase) >= 0 ? "Couldn't unpack the upscaler. Check that the disk isn't full, then try again."
                    : "Couldn't get the upscaler. Check your connection, then try again.");
            }
            finally { one.Release(); }
        }
    }
}
