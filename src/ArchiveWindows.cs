using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The archive windows: Compress, the password box, and the progress window with Open folder.

    // what to pack and how; Ask is filled in when Compress is pressed
    class CompressDialog : DarkDialog
    {
        readonly Segmented type, level;
        readonly DarkBox name, password;
        readonly Toggle hide;
        readonly SLabel why, note;
        readonly List<string> paths;
        public PackAsk Ask { get; private set; }

        public CompressDialog(IList<string> what, float s) : base("Compress", s, 410)
        {
            paths = what.ToList();
            SLabel Word(string text, int y) { var l = new SLabel { Text = text, Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(y + 8)), Size = new Size(S(96), S(22)), BackColor = Theme.Bg, UseMnemonic = false }; Controls.Add(l); return l; }
            Word("Name", 58); name = new DarkBox(s) { Location = new Point(S(124), S(58)), Size = new Size(S(312), S(36)) };
            name.Box.Text = Archives.DefaultName(paths);
            Word("Format", 104); type = new Segmented(s, "ZIP", "7z") { Location = new Point(S(124), S(104)) };
            Word("Size", 148); level = new Segmented(s, "Fast", "Balanced", "Smallest") { Location = new Point(S(124), S(148)), Index = 1 };
            Word("Password", 192); password = new DarkBox(s) { Location = new Point(S(124), S(192)), Size = new Size(S(312), S(36)) };
            password.Box.UseSystemPasswordChar = true;
            hide = new Toggle("Hide file names", s) { Location = new Point(S(124), S(236)), Size = new Size(S(312), S(28)) };
            note = new SLabel { Font = Theme.Body(9f), ForeColor = Theme.Dim, Location = new Point(S(124), S(268)), Size = new Size(S(312), S(36)), BackColor = Theme.Bg, UseMnemonic = false };
            why = new SLabel { Font = Theme.Body(9f), ForeColor = Theme.Red, Location = new Point(S(24), S(308)), Size = new Size(S(412), S(44)), BackColor = Theme.Bg, UseMnemonic = false };
            Controls.AddRange(new Control[] { name, type, level, password, hide, note, why });
            Buttons("Compress", "Cancel", S(358));
            type.Picked += i => Look();
            password.Box.TextChanged += (o, e) => Look();
            EnterIn(name, Accept); EnterIn(password, Accept);
            FormClosing += (o, e) => { if (DialogResult == DialogResult.OK && !Take()) e.Cancel = true; };
            Look();
        }

        string Type => type.Index == 1 ? "7z" : "zip";
        void Look()
        {
            bool locked = password.Box.Text.Length > 0;
            hide.Visible = Type == "7z" && locked;
            note.Text = !locked ? "" : Type == "zip" ? "Windows' own zip folder can't open a locked ZIP. Refill and 7-Zip can." : "";
            why.Text = Archives.PasswordNo(Type, password.Box.Text) ?? "";
        }

        bool Take()
        {
            Look();
            if (why.Text.Length > 0) return false;
            string n = name.Box.Text.Trim();
            if (n.Length > 0)
            {
                string bad = Engine.BadName(n);
                if (bad != null) { why.Text = bad; return false; }
            }
            Ask = new PackAsk
            {
                Paths = paths.ToList(), Name = n.Length > 0 ? n : null, Type = Type, Level = (PackLevel)level.Index,
                Password = password.Box.Text.Length > 0 ? password.Box.Text : null, HideNames = Type == "7z" && password.Box.Text.Length > 0 && hide.On,
            };
            return true;
        }

        void Accept() { DialogResult = DialogResult.OK; Close(); }

        // tests
        public void SetForTest(string typed, int format, bool hideNames) { password.Box.Text = typed; type.Index = format; hide.On = hideNames; Look(); }
        public void SetNameForTest(string n) { name.Box.Text = n; }
        public bool TakeForTest() => Take();
        public string WhyForTest => why.Text;
        public Label WhyLabelForTest => why;
    }

    class ArchivePasswordDialog : DarkDialog
    {
        readonly DarkBox box;
        public string Value => box.Box.Text;

        public ArchivePasswordDialog(string file, bool wrong, float s) : base("Password", s, 200)
        {
            var l = new SLabel { Text = wrong ? "That password didn't work. Try again." : "\"" + file + "\" is locked.", Font = Theme.Body(9.5f), ForeColor = wrong ? Theme.Red : Theme.Sub, Location = new Point(S(24), S(56)), Size = new Size(S(412), S(24)), BackColor = Theme.Bg, UseMnemonic = false };
            box = new DarkBox(s) { Location = new Point(S(24), S(88)), Size = new Size(S(412), S(36)) };
            box.Box.UseSystemPasswordChar = true;
            Controls.Add(l); Controls.Add(box);
            Buttons("Unlock", "Cancel", S(146));
            Shown += (o, e) => box.Box.Focus();
            FormClosing += (o, e) => { if (DialogResult == DialogResult.OK && Value.Length == 0) e.Cancel = true; };
            EnterIn(box, () => { DialogResult = DialogResult.OK; Close(); });
        }
    }

    // one job at a time on a worker thread: a bar, the file it is at, speed and time left, then Open folder.
    // Not modal, so Refill stays usable; closing it stops the job.
    class ArchiveWindow : DarkDialog
    {
        // one job: run it (off the UI thread), and say what came of it
        public sealed class Job
        {
            public string Title, File;                                 // "Extracting", "photos.zip"
            public Func<ArchiveProgress, string, Outcome> Run;         // the password, or null
            public bool Agreed;                                        // he said yes to Outcome.Ask: run again, and this time do it
            public bool Stays;                                         // what it says is the point (a check): never closed by itself
        }
        public sealed class Outcome
        {
            public string Made, Error, Done;                           // Made: the new folder or file; Done: what to say
            public bool NeedsPassword, Cancelled;
            public string Ask, AskTitle, Yes;                          // a question first; no answers it with nothing done
            public bool OnlyCopy;                                      // the archive is gone: Made is all there is
            public bool Halfway;                                       // stopped with some of it done, and Error says what is where
        }

        // The window can go while its job is still stopping. Refill waits for it: the job takes its working folder away itself
        static readonly List<Task> working = new List<Task>();
        public static readonly List<ArchiveWindow> Open = new List<ArchiveWindow>();
        public static bool Settle(int ms = 20000)
        {
            Task[] left;
            lock (working) left = working.ToArray();
            try { return Task.WaitAll(left, ms); }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public Func<string, bool, string> AskPassword;                 // (file, it was wrong) -> password, or null to give up
        public Func<string, string, bool> Question;                    // tests: (title, text) -> yes
        public event Action<string> Made, OnlyCopy;
        readonly Queue<Job> jobs;
        readonly SLabel now, detail;
        readonly FlatBtn open, stop;
        readonly Timer tick = new Timer { Interval = 150 };
        ArchiveProgress progress;
        Job job;
        string password, made;
        bool running, failed, leaving;
        // done with nothing left to read: the window goes by itself after a moment, if Settings says so
        const int CloseAfter = 4000;
        readonly Timer away = new Timer { Interval = 100 };
        int awayLeft;
        void CountDown(int ms, bool held) { if (awayLeft <= 0 || held) return; awayLeft -= ms; if (awayLeft <= 0) { away.Stop(); Close(); } }
        public int ClosesInForTest => Math.Max(0, awayLeft);
        public void CountForTest(int ms, bool held) => CountDown(ms, held);
        IDisposable hold;                                              // updates and the uninstaller wait while it is held (Updater.HoldArchive)
        void LetGo() { hold?.Dispose(); hold = null; }
        int percent = -1;
        public bool Running => running;
        public bool Packing => job?.Title == "Compressing";             // what Made just named: a new archive, not what came out of one
        public string SaidForTest => detail.Text;
        protected override bool Plain => true;

        public ArchiveWindow(IEnumerable<Job> list, float s) : base("Archive", s, 200)
        {
            jobs = new Queue<Job>(list);
            ShowInTaskbar = true; MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            // the heading is the job, not "Archive"
            Controls.OfType<SLabel>().First().Visible = false;
            now = new SLabel { Font = Theme.UiTitle(12f), ForeColor = Theme.Text, Location = new Point(S(24), S(20)), Size = new Size(S(412), S(30)), AutoEllipsis = true, BackColor = Theme.Bg, UseMnemonic = false };
            detail = new SLabel { Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(94)), Size = new Size(S(412), S(44)), AutoEllipsis = true, BackColor = Theme.Bg, UseMnemonic = false };
            open = new FlatBtn("Open folder", s, true) { Location = new Point(S(306), S(146)), Width = S(130), Visible = false };
            stop = new FlatBtn("Cancel", s) { Location = new Point(S(186), S(146)), Width = S(110) };
            open.Click += (o, e) => { OpenIt(); Close(); };
            stop.Click += (o, e) => Close();
            Controls.AddRange(new Control[] { now, detail, open, stop });
            tick.Tick += (o, e) => Look();
            // the mouse on it, a question or a menu open: the time stands still
            away.Tick += (o, e) => CountDown(away.Interval, Bounds.Contains(Cursor.Position) || !CanFocus || OwnedForms.Length > 0 || KitMenu.Current != null && !KitMenu.Current.IsDisposed && KitMenu.Current.Visible);
            Shown += (o, e) => Next();
            FormClosing += (o, e) =>
            {
                jobs.Clear(); progress?.Cancel();
                // a freeing unpack stops between two files and then says what is where: worth waiting for
                if (running && job.Agreed && !leaving && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; tick.Stop(); detail.Text = "Stopping..."; return; }
                tick.Stop();
            };
            Open.Add(this);
            FormClosed += (o, e) => Open.Remove(this);
        }

        // Refill closes: a job that is still working finishes, in this window. Minibar's Stop (--exit) can't wait: the job stops cleanly
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_EXIT && m.Msg != 0) { if (hold != null && m.WParam == Native.LetFinish) return; leaving = true; Close(); return; }
            base.WndProc(ref m);
        }

        void Next()
        {
            if (jobs.Count == 0) return;
            job = jobs.Dequeue(); password = null;
            Start();
        }

        void Start()
        {
            if (hold == null) hold = Updater.HoldArchive();
            running = true; failed = false; made = null; percent = -1; away.Stop(); awayLeft = 0;
            progress = new ArchiveProgress();
            Text = job.Title + " " + job.File;
            now.Text = Text; detail.Text = "Starting...";
            Fit("");
            open.Visible = false; stop.Text = "Cancel"; stop.Invalidate();
            Invalidate(BarRect);
            tick.Start();
            var at = progress; var work = job; string typed = password;
            var ui = UiTasks.Here;   // this window's own thread, whatever Current says (see UiTasks)
            var task = Task.Run(() =>
            {
                Outcome got;
                try { got = work.Run(at, typed); }
                catch (Exception ex) { Log.Crash(ex); got = new Outcome { Error = ex.Message }; }
                Task.Factory.StartNew(() => Finished(got), System.Threading.CancellationToken.None, TaskCreationOptions.None, ui);
            });
            lock (working) { working.RemoveAll(t => t.IsCompleted); working.Add(task); }
        }

        void Finished(Outcome got)
        {
            running = false; tick.Stop();
            void Tell() { if (got.Made != null) (got.OnlyCopy ? OnlyCopy : Made)?.Invoke(got.Made); }
            if (IsDisposed || Disposing) { Tell(); LetGo(); return; }
            if (got.Ask != null)
            {
                if (progress.Cancelled) got = new Outcome { Cancelled = true };
                else if (Question != null ? Question(got.AskTitle, got.Ask) : Sure(got)) { job.Agreed = true; Start(); return; }
                else got = new Outcome { Cancelled = true };
            }
            if (got.NeedsPassword)
            {
                string typed = AskPassword != null ? AskPassword(job.File, password != null) : Ask(job.File, password != null);
                if (typed != null) { password = typed; Start(); return; }
                got = new Outcome { Cancelled = true };
            }
            Tell();
            if (got.Cancelled) { if (jobs.Count > 0) Next(); else { LetGo(); Close(); } return; }
            failed = got.Error != null;
            if (failed || jobs.Count == 0) LetGo();
            // several archives: on to the next, but stop on one that failed so it can be read
            if (!failed && jobs.Count > 0) { Next(); return; }
            made = got.Made;
            Fit(got.Error ?? got.Done ?? "");
            percent = failed ? 0 : 100;
            now.Text = failed ? got.Halfway ? "Stopped halfway" : "Couldn't finish" : "Done";
            detail.Text = got.Error ?? got.Done ?? "";
            open.Visible = made != null;
            stop.Text = "Close"; stop.Invalidate();
            Invalidate(BarRect);
            if (!failed && !job.Stays && !got.OnlyCopy && Settings.Load().ArchiveClose) { awayLeft = CloseAfter; away.Start(); }
        }

        bool Sure(Outcome q)
        {
            using (var d = new DarkConfirm(q.AskTitle, q.Ask, q.Yes, s)) return d.ShowDialog(this) == DialogResult.OK;
        }

        // two lines usually; the window grows for a longer one, so what happened is never cut short
        void Fit(string text)
        {
            int need = text.Length == 0 ? 0 : TextRenderer.MeasureText(text, detail.Font, new Size(S(406), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height + S(6);
            int more = Math.Max(S(44), need) - detail.Height;
            if (more == 0) return;
            detail.Height += more; open.Top += more; stop.Top += more;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + more);
        }
        internal bool FitsForTest => detail.Height >= TextRenderer.MeasureText(detail.Text, detail.Font, new Size(S(406), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height && stop.Top >= detail.Bottom && ClientSize.Height >= stop.Bottom + S(10);

        string Ask(string file, bool wrong)
        {
            using (var d = new ArchivePasswordDialog(file, wrong, s)) return d.ShowDialog(this) == DialogResult.OK ? d.Value : null;
        }

        void Look()
        {
            if (!running) return;
            int p = progress.Percent;
            var bits = new List<string>();
            if (p >= 0) bits.Add(p + "%");
            double speed = progress.Speed; if (speed > 0) bits.Add(Fmt.Bytes((long)speed) + "/s");
            var left = progress.Left; if (left != null) bits.Add(Span(left.Value) + " left");
            string file = Path.GetFileName((progress.Current ?? "").TrimEnd('\\', '/'));
            string text = bits.Count == 0 && file.Length == 0 ? "Working..." : string.Join(" \u00b7 ", bits) + (file.Length > 0 ? "\n" + file : "");
            if (detail.Text != text) detail.Text = text;
            if (p != percent) { percent = p; Invalidate(BarRect); }
        }

        internal static string Span(TimeSpan t) => t.TotalHours >= 1 ? (int)t.TotalHours + " h " + t.Minutes + " min" : t.TotalMinutes >= 1 ? (int)t.TotalMinutes + " min " + t.Seconds + " s" : Math.Max(1, (int)t.TotalSeconds) + " s";

        Rectangle BarRect => new Rectangle(S(24), S(68), S(412), S(10));
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var r = BarRect;
            if (r.Width <= 0) return;
            Theme.Fill(e.Graphics, r, Theme.Track, r.Height / 2);
            int w = r.Width * Math.Max(0, percent) / 100;
            if (w >= r.Height) Theme.Fill(e.Graphics, new Rectangle(r.X, r.Y, w, r.Height), failed ? Theme.Red : Theme.Accent, r.Height / 2);
        }

        void OpenIt()
        {
            if (made == null) return;
            try
            {
                if (Directory.Exists(made)) Process.Start(new ProcessStartInfo(made) { UseShellExecute = true })?.Dispose();
                else Process.Start(EnginePacks.SystemTool("explorer.exe"), "/select,\"" + made + "\"")?.Dispose();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void Dispose(bool disposing) { if (disposing) { tick.Dispose(); away.Dispose(); Open.Remove(this); if (!running) LetGo(); } base.Dispose(disposing); }

        // ------------------------------------------------------------ the jobs
        // into: the folder the new folder goes in; null = beside the archive
        public static Job ExtractJob(string archive, string into)
        {
            var job = new Job { Title = "Extracting", File = Path.GetFileName(archive) };
            job.Run = (at, password) =>
            {
                var half = Shrink.Look(archive, into);
                if (half?.Busy != null) return new Outcome { Error = char.ToUpperInvariant(half.Busy[0]) + half.Busy.Substring(1) + "." };
                if (job.Agreed) return Freed(archive, into, half, at);
                if (half != null && half.Folder == null) return new Outcome
                {
                    AskTitle = "Get the rest out?", Yes = "Get the rest",
                    Ask = "\"" + job.File + "\": " + Shrink.EmptyWords(half.Empty) + ", and Refill has no notes about it. It can take the other files out. The archive stays as it is.",
                };
                if (half != null) return new Outcome
                {
                    AskTitle = "Carry on unpacking?", Yes = "Carry on",
                    Ask = "\"" + job.File + "\" was being unpacked into \"" + Path.GetFileName(half.Folder) + "\" and didn't finish. Refill checks what is already out and unpacks the rest.\n\n" + ForGood,
                };
                var r = Unpack.Run(archive, new UnpackAsk { Password = password, Into = into, Progress = at });
                if (r.NoRoom && string.IsNullOrEmpty(password))
                {
                    string no = MayFree(archive, into, out long needs);
                    if (no == null && Settings.Load().ArchiveFree) return new Outcome
                    {
                        AskTitle = "Not enough room for both", Yes = "Unpack and free",
                        Ask = char.ToUpperInvariant(r.Error[0]) + r.Error.Substring(1) + ".\n\nIt fits if Refill frees the archive on the way: each file is written and checked before its part of the archive goes. "
                            + "If it stops halfway, Extract carries on from there.\n\n" + ForGood,
                    };
                    if (no == null) r.Error += ". Settings > Downloads > \"Free a ZIP while it unpacks\" can make it fit";
                    else Log.Write("not offered to free " + job.File + ": " + no);
                }
                return new Outcome
                {
                    Made = r.Folder, NeedsPassword = r.NeedsPassword && !r.NeedsPack, Cancelled = r.Cancelled,
                    Error = r.Folder != null || r.Cancelled || r.NeedsPassword && !r.NeedsPack ? null : r.Error ?? "It couldn't be unpacked.",
                    Done = r.Folder == null ? null : ExtractedWords(r.Folder),
                };
            };
            return job;
        }

        internal static string ExtractedWords(string made) => (System.IO.File.Exists(made) ? "Extracted " : "Extracted into ") + Path.GetFileName(made);

        const string ForGood = "The archive can't be brought back: its files leave it one by one, then it is deleted for good, not to the Recycle Bin. There is no Undo.";

        // why this archive can't be freed while it unpacks, or null. One he told Refill never to touch isn't, nor is one that
        // goes into such a folder. Asked of the real places too, past any link
        static string MayFree(string archive, string into, out long needs)
        {
            needs = 0;
            string dir = into ?? Path.GetDirectoryName(Paths.Full(archive));
            var ops = FileByHand.Ops(null, out _, out _);
            foreach (var d in new[] { dir, Disk.Real(dir) }) if (!ops.MayPutInto(d, out string why)) return why;
            return MayEmpty(archive) ?? Shrink.WhyNot(archive, into, out needs);
        }

        static string MayEmpty(string archive)
        {
            var ops = FileByHand.Ops(null, out _, out _);
            foreach (var f in ArchiveSet.Parts(ArchiveSet.First(archive)))
                foreach (var x in new[] { f, Disk.Real(f) }) if (!ops.MayChange(x, out string why)) return why;
            return null;
        }

        static Outcome Freed(string archive, string into, Shrink.Half half, ArchiveProgress at)
        {
            // things can change while a question is open
            string no = half == null ? MayFree(archive, into, out _) : half.Folder != null ? MayEmpty(archive) : null;
            if (no != null) return new Outcome { Error = char.ToUpperInvariant(no[0]) + no.Substring(1).TrimEnd('.') + "." };
            var r = Shrink.Run(archive, into, at);
            string error = r.Error == null ? null : char.ToUpperInvariant(r.Error[0]) + r.Error.Substring(1);
            return new Outcome
            {
                Made = r.Folder, OnlyCopy = true, Cancelled = r.Cancelled, Halfway = r.Halfway, Error = r.Folder != null || r.Cancelled ? null : error,
                Done = r.Folder == null ? null : "Extracted into " + Path.GetFileName(r.Folder) + ". " + (r.Note ?? "The archive is gone."),
            };
        }

        public static Job TestJob(string archive) => new Job
        {
            Title = "Checking", File = Path.GetFileName(archive), Stays = true,
            Run = (at, password) =>
            {
                var r = Archives.Test(archive, password, at);
                bool ask = r.NeedsPassword && !r.NeedsPack;
                return new Outcome { NeedsPassword = ask, Cancelled = r.Cancelled, Error = ask || r.Cancelled ? null : r.Error, Done = "No damage found." };
            },
        };

        public static Job CompressJob(PackAsk ask) => new Job
        {
            Title = "Compressing", File = (ask.Name ?? Archives.DefaultName(ask.Paths)) + "." + ask.Type,
            Run = (at, password) =>
            {
                ask.Progress = at;
                var r = Archives.Compress(ask);
                return new Outcome
                {
                    Made = r.File, Cancelled = r.Cancelled, Error = r.File != null || r.Cancelled ? null : r.Error ?? "It couldn't be compressed.",
                    Done = r.File == null ? null : "Made " + Path.GetFileName(r.File) + (r.LinksLeftOut > 0 ? ". Links to other places were left out." : ""),
                };
            },
        };
    }
}
