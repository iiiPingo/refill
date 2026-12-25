using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The small window for a new download. It starts by itself; one press on a folder says where it goes, then the window
    // shrinks to a bar with the progress, and at the end offers Show and Open. Several downloads share the one window.
    // From the browser it opens on its own (no main window needed); from the Downloads page it opens over the window.
    sealed class QuickWindow : Form, IScaled, IGlassy
    {
        enum Step { Pick, Paste, Bar, Done }

        // one download in the window
        sealed class One
        {
            public DlRequest Req;
            public string Id = "", To = "", Name = "", As = "", Sub = "", Error = "", Say = "";
            public bool Checked, Starting, Begun, Picked, Dropped, Placing, Tall, Named, OthersOwn;
            public bool? Temp, Unzip;
            public int Priority;
            public List<DlItem> Items = new List<DlItem>();
            public DateTime Since;              // finished and waiting for a folder: when the wait began
            public double Waited;               // seconds of it the pointer was elsewhere
            public Bitmap Pic, Cut; public float CutRad; public bool PicAsked;
            public void Free() { Pic?.Dispose(); Cut?.Dispose(); Pic = Cut = null; }
            public string Landed = "";
            public OpControl Control;

            public DlItem Main => Items.FirstOrDefault(x => x.Id == Id) ?? Items.FirstOrDefault();
            public bool Ready => Items.Count > 0 && Items.All(x => x.State == "place");
            public bool Finished => Items.Count > 0 && Items.All(x => x.State == "done");
            public bool Failed => Items.Any(x => x.State == "error");
            public bool Paused => Items.Count > 0 && Items.All(x => x.State == "paused" || x.State == "done" || x.State == "error") && Items.Any(x => x.State == "paused");
            public bool Moving => Items.Any(x => x.State == "waiting" || x.State == "active" || x.State == "job") || Placing;
            public long Size => Items.Any(x => x.Size <= 0) ? 0 : Items.Sum(x => x.Size);
            public long Have => Items.Sum(x => Math.Min(x.Have, x.Size));
            public double Part => Ready || Finished ? 1 : Size > 0 ? Math.Min(1, Have / (double)Size) : -1;
        }

        public const int MaxWaiting = 30;
        public const int WaitSeconds = 10, DoneSeconds = 6;
        const string Title = "New download";   // the popups find it by this and keep off it

        readonly float s;
        readonly Settings st;
        One cur;
        readonly List<One> waiting = new List<One>();   // shown after this one
        readonly List<One> going = new List<One>();     // picked, on their way
        Step step;
        readonly DarkBox box;                           // a new name, or the next link while it is pinned with nothing to show
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        readonly ToolTip tips = new ToolTip();
        readonly Font fName, fSub, fLabel, fBar, fPct;
        readonly Timer beat;                            // runs only while something moves or a wait is counted
        bool renaming, allHere, pinned, remember, menuOpen, pickerOpen, looking, lookAgain;
        double doneFor;
        DateTime lastBeat;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);

        public static Func<Settings, DlRequest, DlResult> AddHook;   // tests
        public static Action<string, bool> LaunchHook;               // tests: Open and Show
        public event Action Added;                                   // the first download was taken over (the page's box can clear)
        public int Waiting => waiting.Count;
        public bool Sample;   // Settings > Popups > Try it: the window itself, but nothing is asked, downloaded or kept
        public Point SpotOf(string spot) => QuickDl.CornerSpot(Screen.FromControl(this).WorkingArea, Size, spot, S(14), 0);

        public QuickWindow(Settings settings, DlRequest r, float scale)
        {
            st = settings; s = scale;
            Text = Title;
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;          // it waits for an answer, so it can be found again with Alt+Tab
            pinned = settings.DlQuickPin;
            TopMost = pinned;
            KeyPreview = true;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fName = Theme.UiTitle(12f); fSub = Theme.Body(9f); fLabel = Theme.UiSemi(9f); fBar = Theme.UiSemi(10f); fPct = Theme.Body(9f);
            box = new DarkBox(s) { Visible = false };
            box.Box.TextChanged += (o, e) => TakePasted();
            box.Box.HandleCreated += (o, e) => Ux.Cue(box.Box, "Paste a link, a magnet or a torrent file path");
            Controls.Add(box);
            beat = new Timer { Interval = 500 };
            beat.Tick += (o, e) => { try { Beat(); } catch (Exception ex) { Log.Crash(ex); } };
            if (GlassUi.On) { floats = GlassUi.Ready(); if (floats) Opacity = .01; }
            cur = Take(r);
            Go(Step.Pick);
            Shown += (o, e) =>
            {
                if (pinned || raised) Native.KeepOnTop(Handle, true);
                FocusFirst();
                foreach (var one in new[] { cur }.Concat(waiting).Where(x => x != null).ToList()) Begin(one);
            };
        }

        One Take(DlRequest r)
        {
            var one = new One { Req = r, Name = QuickDl.Suggest(r, st), Temp = r.Temp ? true : (bool?)null };
            var k = QuickDl.IsTorrent(r) ? null : Classifier.ByExtension(one.Name);
            one.Tall = k == Kind.Images || k == Kind.Videos || k == Kind.Logos || k == Kind.PFPs;
            return one;
        }

        // ------------------------------------------------------------ starting
        // Refill starts it now, unless there is a question first: a torrent, a link through the debrid service, a file he has,
        // a drive without the room. Those wait for the folder press.
        void Begin(One one)
        {
            if (one.Checked) return;
            one.Checked = true;
            if (Sample) { one.Sub = "Just a test, nothing is downloaded."; Repaint(); return; }
            string route = QuickDl.Route(st, one.Req);
            if (route.Length > 0 || QuickDl.IsTorrent(one.Req)) { one.Sub = route; Repaint(); return; }
            Task.Run(() => Question(one)).ContinueWith(t =>
            {
                if (IsDisposed || one.Dropped || one.Begun) return;
                one.Sub = t.IsFaulted ? "" : t.Result;
                if (one.Sub.Length == 0) Start(one, false); else Repaint();
            }, UiTasks.Here);
        }

        string Question(One one)
        {
            string note = QuickDl.DuplicateNote(st, QuickDl.Duplicate(st, one.Name, one.Req.SizeHint, st.DownloadDir));
            if (note.Length > 0) return note;
            long free = one.Req.SizeHint > 0 ? Downloads.FreeBytes(st.DownloadDir) : -1;
            return free >= 0 && free < one.Req.SizeHint ? "It needs " + Fmt.Bytes(one.Req.SizeHint) + " and only " + Fmt.Bytes(free) + " is free." : "";
        }

        void Start(One one, bool paused)
        {
            if (Sample) { one.Dropped = true; if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Close); return; }
            if (one.Begun) return;
            one.Begun = one.Starting = true; one.Error = "";
            bool plain = QuickDl.Route(st, one.Req).Length == 0 && !QuickDl.IsTorrent(one.Req);
            string to = one.To, folder = to.Length > 0 && to != Downloads.Auto ? to : "";
            var r = QuickDl.Build(one.Req, one.As.Length > 0 ? one.As : one.Named || one.Req.Name.Length > 0 ? one.Name : "", folder.Length > 0 && !plain ? folder : st.DownloadDir, plain || folder.Length == 0, paused, st);
            r.Named &= r.Name.Length > 0;
            r.Ask = plain; r.To = to; r.Temp = one.Temp ?? one.Req.Temp;
            r.UnzipPick = one.Unzip == null ? one.Req.UnzipPick ?? "" : one.Unzip.Value ? "yes" : "no";
            Task.Run(() => (AddHook ?? Downloads.Add)(st, r)).ContinueWith(t =>
            {
                one.Starting = false;
                var res = t.IsFaulted ? DlResult.Fail(t.Exception?.GetBaseException().Message ?? "") : t.Result;
                if (res.Error == null && !res.Duplicate && res.Item != null) one.Id = res.Item.Id;
                if (IsDisposed || one.Dropped)
                {
                    if (one.Id.Length > 0) { if (one.Dropped) Task.Run(() => Drop(one.Id)); else LetGo(new[] { one }); }
                    else if (!one.Dropped && !res.Duplicate) Notices.Add("Couldn't add " + one.Name, res.Error ?? "");
                    return;
                }
                if (one.Id.Length == 0)
                {
                    one.Begun = false; one.Picked = false;
                    one.Error = res.Duplicate ? "It's already on the Downloads page." : string.IsNullOrEmpty(res.Error) ? "Couldn't start it." : res.Error;
                    if (going.Remove(one)) { if (cur != null) waiting.Insert(0, one); else { cur = one; Go(Step.Pick); } }
                    Repaint();
                    return;
                }
                one.Items = new List<DlItem> { res.Item };
                if (paused) { LetGo(new[] { one }); Forget(one); Native.TellChanged(); return; }
                Tell(one);
                if (one.Priority != 0) SetPriority(one, one.Priority);
                Native.TellChanged();
                Kick();
            }, UiTasks.Here);
            Added?.Invoke(); Added = null;
            Repaint(); Kick();
        }

        // what he changed here, onto the download itself
        void Tell(One one)
        {
            if (one.Id.Length == 0) return;
            string to = one.To, name = one.As; bool? temp = one.Temp, unzip = one.Unzip;
            Task.Run(() =>
            {
                try
                {
                    Downloads.Tell(one.Id, x =>
                    {
                        if (x.Hold) { if (to.Length > 0) x.To = to; if (name.Length > 0) { x.As = name; x.Name = name; } }
                        if (temp != null) x.Temp = temp.Value;
                        if (unzip != null) x.UnzipPick = unzip.Value ? "yes" : "no";
                    });
                }
                catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(t => { if (!IsDisposed) { Native.TellChanged(); Kick(); } }, UiTasks.Here);
        }

        void SetPriority(One one, int p)
        {
            one.Priority = p;
            if (one.Id.Length > 0) Do(() => Downloads.SetPriority(st, new[] { one.Id }, p));
        }

        // something off this thread, then a fresh look here and on the Downloads page
        void Do(Func<string> job)
        {
            Task.Run(() => { try { return job(); } catch (Exception ex) { Log.Crash(ex); return ex.Message; } }).ContinueWith(t =>
            {
                if (t.Result != null) Log.Write("small download window: " + t.Result);
                Native.TellChanged();
                if (!IsDisposed) Kick();
            }, UiTasks.Here);
        }

        static void Drop(string id) { try { string no = Downloads.Cancel(id); if (no != null) Log.Write("cancel: " + no); Native.TellChanged(); } catch (Exception ex) { Log.Crash(ex); } }

        // ------------------------------------------------------------ the pick
        string Bright => remember ? "" : st.DlQuickFolder.Length > 0 && Folder(st.DlQuickFolder) ? st.DlQuickFolder : "";
        string Default => Bright.Length > 0 ? Bright : Downloads.Auto;
        static bool Folder(string d) { try { return Directory.Exists(d); } catch { return false; } }

        void Pick(string to)
        {
            if (step != Step.Pick || cur == null || cur.Starting && cur.Dropped) return;
            if (renaming) EndRename(true);
            if (to != Downloads.Auto)
            {
                QuickDl.SaveRecent(to);
                st.DlRecent = QuickDl.Remember(st.DlRecent, to, st.DownloadDir);
                if (remember && !Sample) { st.DlQuickFolder = to; QuickDl.SaveWindowChoice(to, pinned); }
            }
            var them = new List<One> { cur };
            if (allHere) { them.AddRange(waiting); waiting.Clear(); }
            remember = allHere = false;
            foreach (var one in them)
            {
                one.To = to; one.Picked = true; one.Checked = true;
                going.Add(one);
                if (!one.Begun) Start(one, false); else Tell(one);
            }
            cur = null;
            Next();
        }

        void Next()
        {
            if (waiting.Count > 0)
            {
                cur = waiting[0]; waiting.RemoveAt(0);
                cur.Waited = 0;
                Go(Step.Pick);
                Begin(cur);
            }
            else if (pinned) Go(Step.Paste);
            else if (going.Count > 0) Go(Step.Bar);
            else { Close(); return; }
            Kick();
        }

        // it is out of the window: cancelled on the page, failed, or handed over
        void Forget(One one)
        {
            one.Free();
            going.Remove(one); waiting.Remove(one);
            if (cur == one) { cur = null; EndRename(false); Next(); }
            else if (step == Step.Bar && going.Count == 0) Close();
            else Repaint();
        }

        void PickFolder()
        {
            pickerOpen = true;
            string got;
            try { got = FolderPicker.Pick(this, "Save the download in", Bright.Length > 0 ? Bright : st.DownloadDir); }
            finally { pickerOpen = false; }
            if (!string.IsNullOrEmpty(got) && !IsDisposed) Pick(got);
        }

        // Esc or X: this download is dropped, with what there was of it. At the end X only closes.
        void Cross()
        {
            if (renaming) { EndRename(false); return; }
            if (step == Step.Pick && cur != null)
            {
                var one = cur;
                one.Dropped = true; one.Control?.Cancel();
                if (one.Id.Length > 0) { string id = one.Id; Task.Run(() => Drop(id)); }
                Forget(one);
            }
            else if (step == Step.Bar)
            {
                foreach (var one in going.ToList())
                {
                    if (one.Finished) continue;
                    one.Dropped = true; one.Control?.Cancel();
                    if (one.Id.Length == 0) continue;
                    var ids = one.Items.Count > 0 ? one.Items.Where(x => x.State != "done").Select(x => x.Id).ToList() : new List<string> { one.Id };
                    Task.Run(() => { for (int go = 0; go < 20 && one.Placing; go++) System.Threading.Thread.Sleep(100); foreach (var id in ids) Drop(id); });
                }
                Close();
            }
            else Close();
        }

        void StartLater()
        {
            var one = cur;
            if (one == null) return;
            one.To = Default;
            if (!one.Begun) { one.Checked = true; Start(one, true); return; }
            if (one.Id.Length == 0) return;
            if (one.Ready) { Pick(one.To); return; }
            LetGo(new[] { one });
            Do(() => Downloads.Pause(one.Id));
            Forget(one);
        }

        void PauseAll()
        {
            bool on = going.All(x => x.Paused || x.Finished);
            var ids = going.SelectMany(x => x.Items).Where(x => x.State != "done" && x.State != "error" && x.State != "place").Select(x => x.Id).ToList();
            Do(() => { string no = null; foreach (var id in ids) no = (on ? Downloads.Resume(st, id) : Downloads.Pause(id)) ?? no; return no; });
        }

        void LetGo(IEnumerable<One> them)
        {
            var to = new Dictionary<string, string>();
            foreach (var one in them) if (one.Id.Length > 0) to[one.Id] = one.To.Length > 0 ? one.To : Default;
            try { Downloads.LetGo(to); } catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ keeping up
        bool Counting => cur != null && cur.Ready && !cur.Picked;
        void Kick()
        {
            if (IsDisposed || !IsHandleCreated) return;
            Look();
            bool run = Counting || step == Step.Done || going.Concat(waiting).Concat(new[] { cur }).Any(x => x != null && (x.Starting || x.Moving || x.Picked && x.Ready));
            if (run && !beat.Enabled) { lastBeat = DateTime.UtcNow; beat.Start(); }
            else if (!run) beat.Stop();
        }

        bool Busy => menuOpen || pickerOpen || renaming || dragging || Bounds.Contains(Cursor.Position);
        void Beat()
        {
            var now = DateTime.UtcNow;
            double passed = Math.Min(2, (now - lastBeat).TotalSeconds);
            lastBeat = now;
            bool busy = BusyForTest ?? Busy;
            if (Counting && !busy && (cur.Waited += passed) >= WaitSeconds) { Pick(Default); return; }
            if (step == Step.Done)
            {
                if (!busy && (doneFor += passed) >= DoneSeconds) { Close(); return; }
            }
            Kick();
        }
        public bool? BusyForTest;

        void Look()
        {
            var them = going.Concat(waiting).Concat(new[] { cur }).Where(x => x != null && x.Id.Length > 0).ToList();
            if (them.Count == 0) return;
            if (looking) { lookAgain = true; return; }
            looking = true;
            var ids = them.Select(x => x.Id).ToList();
            var landed = them.Where(x => x.Finished && x.Landed.Length > 0).ToDictionary(x => x, x => x.Items[0].Path);
            Task.Run(() =>
            {
                var l = Downloads.Glance(st, ids);
                var at = landed.ToDictionary(x => x.Key, x => WhereNow(x.Value));   // the sorter may have taken it on
                return (l, at);
            }).ContinueWith(t =>
            {
                looking = false;
                if (IsDisposed) return;
                if (t.IsFaulted) { Log.Write("small download window: " + t.Exception?.GetBaseException().Message); return; }
                foreach (var p in t.Result.at) p.Key.Landed = p.Value;
                foreach (var one in them) See(one, t.Result.l.Where(x => x.Id == one.Id || x.Parent == one.Id).ToList());
                if (IsDisposed) return;
                if (step == Step.Bar && going.Count > 0 && going.All(x => x.Finished)) { doneFor = 0; Go(Step.Done); }
                Repaint();
                if (lookAgain) { lookAgain = false; Kick(); }
                else if (beat.Enabled) { if (!NeedsBeat) beat.Stop(); }
                else if (NeedsBeat) { lastBeat = DateTime.UtcNow; beat.Start(); }
            }, UiTasks.Here);
        }
        bool NeedsBeat => Counting || step == Step.Done || going.Concat(waiting).Concat(new[] { cur }).Any(x => x != null && (x.Starting || x.Moving || x.Picked && x.Ready));

        static History hist;
        static string WhereNow(string path)
        {
            if (Paths.Exists(path)) return path;
            if (hist == null) hist = new History();
            return hist.All.Where(r => r.State == MoveState.Done && Paths.Same(r.From, path)).OrderByDescending(r => r.When).FirstOrDefault()?.To ?? path;
        }

        void See(One one, List<DlItem> now)
        {
            if (one.Dropped) return;
            if (now.Count == 0) { if (one.Items.Count > 0) Forget(one); return; }   // cancelled on the Downloads page
            one.Items = now;
            var it = one.Main;
            if (now.Count == 1 && it.Name.Length > 0) one.Name = it.Name;
            one.Priority = it.Priority;
            if (one.Failed && now.All(x => x.State == "error" || x.State == "done"))
            {
                // it stays on the page with Try again, and the popup says so
                if (one != cur) { LetGo(new[] { one }); Forget(one); return; }
                one.Error = now.First(x => x.State == "error").Error;
            }
            else if (one.Begun && one.Error.Length > 0 && !one.Failed) one.Error = "";
            if (one.Ready && !one.Picked && one == cur) Picture(one, it.Path);
            if (one.Ready && one.Picked && !one.Placing) Place(one);
            if (one.Finished && one.Landed.Length == 0) { one.Landed = it.Path; Picture(one, it.Path); }
        }

        void Place(One one)
        {
            one.Placing = true; one.Control = new OpControl();
            Task.Run(() => Downloads.Place(st, one.Id, true, one.Control)).ContinueWith(t =>
            {
                one.Placing = false;
                if (!t.IsFaulted && t.Result != null) one.Say = "Couldn't use " + QuickDl.Short(one.To);
                if (!IsDisposed) Kick();
            }, UiTasks.Here);
        }

        // read from the downloaded file itself, never fetched
        void Picture(One one, string path)
        {
            if (one.PicAsked || string.IsNullOrEmpty(path) || RowThumbs.KindOf(path) == null) return;
            one.PicAsked = true;
            int px = S(400);
            Task.Run(() => RowThumbs.LoadAny(path, px)).ContinueWith(t =>
            {
                if (t.IsFaulted) return;
                if (IsDisposed || one.Dropped) { t.Result?.Dispose(); return; }
                one.Pic = t.Result;
                Repaint();
            }, UiTasks.Here);
        }

        // ------------------------------------------------------------ another download while it is open
        // It waits here instead of opening a second window. The same file sent twice is only shown once.
        public bool Enqueue(DlRequest r)
        {
            if (IsDisposed || r == null) return false;
            if (new[] { cur }.Concat(waiting).Concat(going).Any(w => w != null && !w.Finished && Same(w.Req, r))) return true;
            if (waiting.Count >= MaxWaiting) return false;
            var one = Take(r);
            if (cur != null) { waiting.Add(one); Go(Step.Pick); }
            else
            {
                foreach (var old in going.Where(x => x.Finished).ToList()) { going.Remove(old); old.Free(); }
                cur = one; Go(Step.Pick);
            }
            if (IsHandleCreated) Begin(one);
            return true;
        }

        static bool Same(DlRequest a, DlRequest b)
        {
            string ua = (a.Url ?? "").Trim(), ub = (b.Url ?? "").Trim();
            if (string.Equals(ua, ub, StringComparison.Ordinal)) return true;
            string na = QuickDl.StartName(a), nb = QuickDl.StartName(b);
            return na.Length > 0 && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase) && Downloads.SiteName(ua) == Downloads.SiteName(ub) && Downloads.SiteName(ua).Length > 0;
        }

        // pinned with nothing to show: a link pasted or typed into the box is the next download
        void TakePasted()
        {
            if (step != Step.Paste) return;
            string t = box.Box.Text.Trim();
            if (t.Length == 0 || !(Downloads.IsTorrent(t) || Downloads.IsWebLink(t))) return;
            Enqueue(new DlRequest { Url = t, Source = "Pasted" });
        }

        // ------------------------------------------------------------ the three steps
        int TopY => cur != null && cur.Tall ? S(154) : S(20);
        void Go(Step to)
        {
            bool was = step == to && buttons.Count > 0;
            step = to;
            hot = null;
            if (step != Step.Pick) EndRename(false);
            var size = to == Step.Pick ? new Size(S(440), TopY + S(130) + (waiting.Count > 0 ? S(40) : 0)) : to == Step.Paste ? new Size(S(440), S(112)) : new Size(S(400), S(56));
            Fit(size);
            if (Visible && to != Step.Pick && glass != null && !glass.Floats && glass.Covers) { Float(); Opacity = .01; }
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            if (to == Step.Pick) FolderButtons();
            if (to == Step.Done) EndButtons();
            if (to == Step.Paste) { box.Bounds = new Rectangle(S(20), S(56), S(400), S(36)); box.Box.Text = ""; box.Visible = true; if (Visible) box.Box.Focus(); }
            else if (!renaming) box.Visible = false;
            Frame();
            if (!was && Visible) FocusFirst();
            Repaint();
        }

        FlatBtn Btn(string text, bool primary, Rectangle at, string hint, Action click)
        {
            int room = S(4), side = room + FlatBtn.BumpRoom(at.Width);   // the capsule itself fills "at"
            var b = new FlatBtn(text, s, primary) { Font = primary ? Theme.UiSemi(10f) : Theme.Word(10f), GlowRoom = room, Bounds = Rectangle.Inflate(at, side, room + 1), AccessibleName = text };
            b.Click += (o, e) => click();
            Controls.Add(b); buttons.Add(b);
            if (hint != null) Hints.Set(tips, b, hint);
            return b;
        }

        void FolderButtons()
        {
            string bright = Bright;
            var dirs = QuickDl.Recent(st).Where(d => !Paths.Same(d, bright.Length > 0 ? bright : "?") && !Paths.Same(d, st.DownloadDir) && Folder(d)).Take(bright.Length > 0 ? 1 : 2).ToList();
            if (bright.Length > 0) dirs.Insert(0, bright);
            int n = dirs.Count + 2, gap = S(8), y = TopY + S(74), x0 = S(20), w = (S(400) - gap * (n - 1)) / n;
            Rectangle At(int i) => new Rectangle(x0 + i * (w + gap), y, i == n - 1 ? S(420) - (x0 + i * (w + gap)) : w, S(36));
            bool sorts = st.On && QuickDl.Watched(st, st.DownloadDir);
            Btn("Auto", bright.Length == 0, At(0), sorts ? "Refill sorts it when it's done" : "It goes to " + QuickDl.Short(st.DownloadDir), () => Pick(Downloads.Auto));
            for (int i = 0; i < dirs.Count; i++) { string d = dirs[i]; Btn(QuickDl.Short(d), i == 0 && bright.Length > 0, At(i + 1), d, () => Pick(d)); }
            Btn("Other", false, At(n - 1), "Pick another folder", PickFolder);
            if (waiting.Count > 0)
            {
                var all = Btn("All here", allHere, new Rectangle(S(420) - S(96), y + S(46), S(96), S(30)), "The folder you press next takes all " + (waiting.Count + 1), () => { allHere = !allHere; Go(Step.Pick); });
                all.Chip = true;
            }
        }

        bool Runs(One one) => GalleryItem.IsProgram(one.Landed) || ClaudeGuard.IsProgram(Path.GetFileName(one.Landed));
        void EndButtons()
        {
            bool open = going.Count == 1 && !Runs(going[0]);
            int x = CrossBox.X - S(8);
            void Add(string text, bool primary, string hint, Action a) { x -= S(66); Btn(text, primary, new Rectangle(x, S(12), S(66), S(32)), hint, a); x -= S(8); }
            if (open) Add("Open", true, null, () => { Launch(going[0].Landed, true); Close(); });
            Add("Show", !open, "Show it in its folder", () => { Launch(going[going.Count - 1].Landed, false); Close(); });
        }
        static void Launch(string path, bool open)
        {
            if (LaunchHook != null) { LaunchHook(path, open); return; }
            try
            {
                if (open) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                else Process.Start(EnginePacks.SystemTool("explorer.exe"), "/select,\"" + path + "\"")?.Dispose();
            }
            catch (Exception ex) { Log.Write("open: " + ex.Message); }
        }

        void FocusFirst()
        {
            if (step == Step.Paste) { box.Box.Focus(); return; }
            (buttons.FirstOrDefault(b => b.Primary && !b.Chip) ?? buttons.FirstOrDefault())?.Focus();
        }

        // ------------------------------------------------------------ a new name
        void Rename()
        {
            if (cur == null || step != Step.Pick) return;
            renaming = true;
            box.Bounds = new Rectangle(TextX - S(2), TopY - S(4), PinBox.X - S(42) - TextX, S(34));
            box.Box.Text = cur.Name;
            box.Visible = true; box.BringToFront();
            box.Box.Focus();
            box.Box.Select(0, Path.GetFileNameWithoutExtension(cur.Name).Length);
            Repaint();
        }
        void EndRename(bool keep)
        {
            if (!renaming) return;
            renaming = false; box.Visible = false;
            string name = Downloads.CleanName(box.Box.Text), ext = Path.GetExtension(cur?.Name ?? "");
            if (keep && cur != null && name.Length > 0 && name != cur.Name)
            {
                if (ext.Length > 0 && Path.GetExtension(name).Length == 0) name += ext;   // a file keeps its type
                cur.Name = cur.As = name; cur.Named = true;
                Tell(cur);
            }
            if (cur != null) FocusFirst();
            Repaint();
        }

        // ------------------------------------------------------------ the "..." menu
        void More()
        {
            var one = cur;
            if (one == null) return;
            var m = Build(one);
            menuOpen = true;
            m.Closed += (o, e) => { menuOpen = false; lastBeat = DateTime.UtcNow; };
            Menus.Even(m);
            var r = MoreBox;
            KitMenu.Open(m, PointToScreen(new Point(r.X, r.Bottom + S(6))), PointToScreen(new Point(0, r.Top - S(6))).Y);
        }
        internal ToolStripDropDown Build(object which = null)
        {
            var one = which as One ?? cur;
            var m = Menus.Make(s);
            bool torrent = QuickDl.IsTorrent(one.Req), plain = !torrent && QuickDl.Route(st, one.Req).Length == 0;
            if (plain) m.Item("Rename", Rename, s);
            var sub = m.Sub("Priority", s).DropDown;
            foreach (var (name, p) in new[] { ("High", Downloads.High), ("Normal", 0), ("Low", Downloads.Low) }) { int v = p; sub.Item(name, () => { SetPriority(one, v); Repaint(); }, s, one.Priority == v); }
            bool temp = one.Temp ?? one.Req.Temp;
            var t = m.Item("Temporary", () => { one.Temp = !temp; Tell(one); }, s, temp);
            t.ToolTipText = "Clean up suggests it after " + st.DlTempDays + (st.DlTempDays == 1 ? " day" : " days");
            if (!torrent && Unpack.IsArchive(one.Name))
            {
                bool un = one.Unzip ?? (one.Req.UnzipPick == "yes" || one.Req.UnzipPick != "no" && st.DlUnzipMode == "always");
                m.Item("Unzip when done", () => { one.Unzip = !un; Tell(one); }, s, un);
            }
            m.Sep(s);
            bool kept = remember || Bright.Length > 0;
            var k = m.Item("Remember this folder", () =>
            {
                if (kept && !Sample) { remember = false; st.DlQuickFolder = ""; QuickDl.SaveWindowChoice("", pinned); } else remember = true;
                Go(Step.Pick);
            }, s, kept);
            k.ToolTipText = kept ? "Press to go back to Auto" : "The folder you press next is used from then on";
            m.ShowItemToolTips = true;
            if (!one.Ready) m.Item("Start later", StartLater, s).ToolTipText = "It waits on the Downloads page until you press Resume";
            m.Item("Don't ask again", () =>
            {
                QuickDl.TurnOff(); st.DlQuick = false;
                allHere = waiting.Count > 0;
                Pick(Default);
            }, s).ToolTipText = "Downloads start and are sorted without this window. Settings > Downloads turns it back on.";
            return m;
        }

        // ------------------------------------------------------------ the window itself
        GlassHost glass;
        readonly bool floats;
        Timer proof;
        Point grab;                // where the pointer was on screen, less the window's corner, when a drag started
        bool dragging, moved, dropped;
        bool raised;               // opened above every window though not pinned; a normal window again once he clicks elsewhere
        IntPtr openedOver;         // the window in front when it opened
        bool hadFocus;
        Timer focusWatch;

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; if (!floats) cp.ClassStyle |= 0x00020000; return cp; }   // CS_DROPSHADOW
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Frame(); }

        // the theme changed while it stayed open (pinned, or waiting for a pick): its colours follow straight away
        public void Retheme(Palette old, Color oldAccent)
        {
            if (IsDisposed) return;
            Theme.Retheme(this, old, oldAccent);
            if (IsHandleCreated) Frame();
        }

        void Frame()
        {
            if (!IsHandleCreated) return;
            try
            {
                int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                bool own = glass != null && glass.Floats;
                int round = own ? 1 : 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners (Windows 11); the glass has its own
                int border = own ? unchecked((int)0xFFFFFFFE) : Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // a new size keeps the corner it stands in
        void Fit(Size size)
        {
            if (ClientSize == size) return;
            if (!IsHandleCreated || !Visible) { ClientSize = size; return; }
            var b = Bounds;
            Rectangle wa;
            try { wa = Screen.FromRectangle(b).WorkingArea; } catch { ClientSize = size; return; }
            bool right = b.Left + b.Width / 2 > wa.Left + wa.Width / 2, low = b.Top + b.Height / 2 > wa.Top + wa.Height / 2;
            int x = right ? b.Right - size.Width : b.Left, y = low ? b.Bottom - size.Height : b.Top;
            Bounds = new Rectangle(Math.Max(wa.Left, Math.Min(x, wa.Right - size.Width)), Math.Max(wa.Top, Math.Min(y, wa.Bottom - size.Height)), size.Width, size.Height);
        }

        // in the corner picked in Settings, on the screen Refill was last on, above any others already there
        public void ShowNearCorner(int stack)
        {
            Location = CornerPlace(stack);
            Show();
            Activate();
            Native.NoFlash(Handle);
        }

        // over Refill's window (the Downloads page), kept on screen
        public void CenterOn(Form owner)
        {
            var b = owner.Bounds;
            var at = new Point(b.Left + (b.Width - Width) / 2, b.Top + (b.Height - Height) / 2);
            try { Location = QuickDl.Placement(new Rectangle(at, Size), Screen.AllScreens.Select(x => x.WorkingArea).ToList()) ?? at; }
            catch { Location = at; }
        }

        // the corner picked in Settings, on the screen Refill's window was last on (settings.ini is read again: the
        // watcher's copy of the settings may be older than the window's)
        Point CornerPlace(int stack)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            try
            {
                var now = Settings.Load();
                wa = QuickDl.HomeArea(now.MainScreenName, now.MainScreenAt, Screen.AllScreens.Select(x => (x.Bounds, x.WorkingArea, x.DeviceName)).ToList(), wa);
                var at = QuickDl.CornerSpot(wa, Size, now.DlQuickCorner, S(14), stack * S(24));
                return QuickDl.Placement(new Rectangle(at, Size), new List<Rectangle> { wa }) ?? at;
            }
            catch (Exception ex) { Log.Write("quick window place: " + ex.Message); return new Point(wa.Right - Width - S(14), wa.Bottom - Height - S(14)); }
        }
        public Point PlaceForTest(int stack) => CornerPlace(stack);

        // it opens above every window, pinned or not, so a download from the browser is never hidden behind it.
        // Not while a game or video is full screen: then it waits behind, as before.
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!pinned && !Native.SomethingFullScreen())
            {
                raised = true;
                openedOver = Native.Foreground();
                TopMost = true;
                Native.KeepOnTop(Handle, true);
                Native.MousePressed();   // forget a click from before it opened
                focusWatch = new Timer { Interval = 150 };
                focusWatch.Tick += (o, a) => WatchFocus();
                focusWatch.Start();
            }
            glass = GlassUi.Wear(this);
            if (glass == null) { Solid(); GlassHost.ShowPainted(this); return; }
            glass.Lost = Solid;
            if (!floats) return;   // the graphics device is still being made: a plain window for now, its own shape comes with the bar
            // a sheet of glass of its own shape: rounded as a card, a capsule as a bar
            Float();
            proof = new Timer { Interval = 250 };   // no picture on the glass by now: the window shows itself instead
            proof.Tick += (o, a) => { proof.Stop(); if (glass != null && glass.Alive && !glass.Covers) glass.Close(); };
            proof.Start();
        }
        void Float()
        {
            glass.Floats = glass.Sheet = true;
            Frame();
        }
        void Solid()
        {
            glass = null;
            if (IsDisposed) return;
            Opacity = 1;
            Frame();
            Invalidate(true);
        }

        void IGlassy.Compose(GlassPen p)
        {
            var r = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);
            if (glass != null && glass.Floats)
            {
                glass.Shape = r; glass.ShapeR = step == Step.Bar || step == Step.Done ? r.Height / 2 : S(22); glass.ShapeShow = 1;
                p.At = GlassPen.Chrome;
                p.Pane(r, glass.ShapeR);
            }
            p.Record(Draw);
        }

        // Windows may not hand it the focus when it opens from the browser, so there's no "deactivated" to wait for:
        // he went to another window, or clicked outside it, and it goes back to being a normal window
        void WatchFocus()
        {
            if (!raised || IsDisposed) { Lower(); return; }
            IntPtr fg = Native.Foreground();
            if (fg == IntPtr.Zero) return;
            if (Native.OwnedBy(fg, Handle)) { hadFocus = true; Native.MousePressed(); return; }
            if (hadFocus || fg != openedOver) { Lower(); return; }
            if (Native.MousePressed() && !Bounds.Contains(Cursor.Position)) Lower();
        }

        // back to a normal window, just below the one he went to (pinned, it stays on top)
        void Lower()
        {
            focusWatch?.Stop();
            if (!raised) return;
            raised = false;
            if (pinned || IsDisposed || !IsHandleCreated) return;
            TopMost = false;
            IntPtr fg = Native.Foreground();
            if (fg != IntPtr.Zero && !Native.OwnedBy(fg, Handle)) Native.PutBelow(Handle, fg);
        }
        public bool RaisedForTest => raised;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_ACTIVATE, inactive: another window took the focus. Its own folder picker or message box doesn't count.
            if (m.Msg == 0x0006 && ((long)m.WParam & 0xFFFF) == 0 && raised && !Native.OwnedBy(m.LParam, Handle))
                try { BeginInvoke((Action)Lower); } catch (Exception hid) { Log.Hidden(hid); }
            // paused, resumed or cancelled on the Downloads page
            else if (m.Msg == Native.WM_CHANGED && m.Msg != 0 && !beat.Enabled) try { Kick(); } catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            raised = false;
            beat.Stop();
            focusWatch?.Stop();
            // what is still under way finishes without the window
            LetGo(going.Concat(waiting).Concat(new[] { cur }).Where(x => x != null && !x.Dropped && !x.Finished).ToList());
            base.OnFormClosed(e);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                beat.Dispose(); focusWatch?.Dispose(); proof?.Dispose(); tips.Dispose();
                foreach (var one in going.Concat(waiting).Concat(new[] { cur })) one?.Free();
                foreach (var f in new[] { fName, fSub, fLabel, fBar, fPct }) f.Dispose();
            }
            base.Dispose(disposing);
        }

        // the pin: on, the window stays open after a pick (ready for the next link) and above other windows
        void TogglePin()
        {
            pinned = !pinned;
            if (raised) { raised = false; focusWatch?.Stop(); }   // pinned or unpinned by hand: the pin decides from now on
            TopMost = pinned;
            if (IsHandleCreated) Native.KeepOnTop(Handle, pinned);
            QuickDl.SaveWindowChoice(st.DlQuickFolder, pinned);
            st.DlQuickPin = pinned;
            if (!pinned && step == Step.Paste) { Next(); return; }
            Repaint();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Cross(); return true; }
            if (key == Keys.Enter)
            {
                if (renaming) { EndRename(true); return true; }
                if (step == Step.Paste) return true;
                if (ActiveControl is FlatBtn b && buttons.Contains(b)) return base.ProcessCmdKey(ref msg, key);   // the one Tab went to
                if (step == Step.Pick) { Pick(Default); return true; }
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        // ------------------------------------------------------------ the mouse
        Rectangle Round(int fromRight, int y) => new Rectangle(ClientSize.Width - (step == Step.Bar || step == Step.Done ? S(13) : S(20)) - S(30) - fromRight * S(36), y, S(30), S(30));
        int RoundY => step == Step.Bar || step == Step.Done ? S(13) : step == Step.Paste ? S(14) : TopY - S(2);
        Rectangle CrossBox => Round(0, RoundY);
        Rectangle PinBox => Round(1, RoundY);
        Rectangle MoreBox => Round(2, RoundY);
        Rectangle PauseBox => Round(1, RoundY);
        int TextX => step == Step.Pick && (cur == null || !cur.Tall) ? S(76) : step == Step.Pick || step == Step.Paste ? S(20) : S(56);

        string hot, down;
        string HitTest(Point p)
        {
            if (CrossBox.Contains(p)) return "x";
            if (step == Step.Bar) return PauseBox.Contains(p) ? "pause" : null;
            if (step == Step.Done) return null;
            if (PinBox.Contains(p)) return "pin";
            return step == Step.Pick && MoreBox.Contains(p) ? "more" : null;
        }
        string HintOf(string part)
        {
            switch (part)
            {
                case "x": return step == Step.Done || step == Step.Paste ? "Close" : step == Step.Bar && going.Count > 1 ? "Cancel all " + going.Count : "Cancel the download";
                case "pin": return pinned ? "Pinned: it stays open and on top. Press to unpin." : "Pin: keep it open for the next link, on top of other windows";
                case "pause": return going.All(x => x.Paused || x.Finished) ? "Resume" : "Pause";
                case "more": return "More";
                default: return null;
            }
        }
        void Hot(string part) { if (part == hot) return; hot = part; Hints.Set(tips, this, HintOf(part)); Repaint(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Hot(HitTest(e.Location));
            if (dragging && (e.Button & MouseButtons.Left) != 0)
            {
                var c = Cursor.Position;
                var to = new Point(c.X - grab.X, c.Y - grab.Y);
                if (to != Location) { Location = to; moved = true; }
            }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hot(null); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dropped = false;   // a drag cut short (Alt+Tab) never got its mouse-up: this press is a fresh one
            down = HitTest(e.Location);
            if (down != null) { Repaint(); return; }
            // move it by its own background
            var c = Cursor.Position;
            grab = new Point(c.X - Location.X, c.Y - Location.Y);
            dragging = true; moved = false;
            Capture = true;   // keeps following a quick drag that leaves the window
        }
        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            if (!moved) return;
            moved = false; dropped = true;
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) EndDrag(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            string was = down; down = null;
            EndDrag();
            Capture = false;
            if (was != null) Repaint();
            if (dropped) { dropped = false; return; }   // the end of a drag never presses a button
            if (e.Button == MouseButtons.Left && was != null && was == HitTest(e.Location)) Press(was);
        }
        void Press(string part)
        {
            if (part == "x") Cross(); else if (part == "pin") TogglePin(); else if (part == "pause") PauseAll(); else if (part == "more") More();
        }

        // ------------------------------------------------------------ the picture
        void Repaint() { if (IsHandleCreated && !IsDisposed) Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try { e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(e.Graphics, this); Draw(e.Graphics); } catch (Exception ex) { Log.Crash(ex); }
        }

        static string Pct(One one) => one.Part >= 0 ? (int)(one.Part * 100) + "%" : "";

        string SubOf(One one)
        {
            if (one.Error.Length > 0) return one.Error;
            string site = QuickDl.Source(one.Req);
            if (!one.Begun) return one.Sub.Length > 0 ? one.Sub : site + (one.Req.SizeHint > 0 ? " · " + Fmt.Bytes(one.Req.SizeHint) : "");
            var it = one.Main;
            string size = one.Size > 0 ? Fmt.Bytes(one.Size) : one.Req.SizeHint > 0 ? Fmt.Bytes(one.Req.SizeHint) : it != null && it.Have > 0 ? Fmt.Bytes(it.Have) : "";
            string how = one.Ready ? "Finished" : it != null && it.Held ? "Waiting for the others" : one.Paused ? "Paused" : one.Starting ? "Starting" : Pct(one);
            string mark = one.Priority > 0 ? "High priority" : one.Priority < 0 ? "Low priority" : "";
            return string.Join(" · ", new[] { site, how, size, mark }.Where(x => x.Length > 0));
        }

        void Draw(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (step == Step.Pick && cur != null) DrawPick(g, cur);
            else if (step == Step.Paste) DrawPaste(g);
            else if (going.Count > 0) DrawBar(g);
            RoundButton.Draw(g, CrossBox, "\uE711", s, 1, hot == "x", down == "x");
            if (step == Step.Pick || step == Step.Paste) RoundButton.Draw(g, PinBox, "\uE718", s, 2, hot == "pin", down == "pin", pinned);   // filled while pinned
            if (step == Step.Pick) RoundButton.Draw(g, MoreBox, "\uE712", s, 3, hot == "more", down == "more");
            if (step == Step.Bar) RoundButton.Draw(g, PauseBox, going.All(x => x.Paused || x.Finished) ? Glyphs.Play : Glyphs.Pause, s, 4, hot == "pause", down == "pause");
        }

        void DrawPick(Graphics g, One one)
        {
            if (one.Tall)
            {
                var pic = new Rectangle(S(20), S(20), S(400), S(120));
                if (one.Pic != null) DrawPic(g, one, pic, S(12), false);
                else DrawIcon(g, one, pic, S(12), 34);
            }
            else if (one.Pic != null) DrawPic(g, one, new Rectangle(S(20), S(20), S(44), S(44)), S(10), true);
            else DrawIcon(g, one, new Rectangle(S(20), S(20), S(44), S(44)), S(10), 22);
            int y = TopY, x = TextX;
            if (!renaming) Ux.Text(g, one.Name.Length > 0 ? one.Name : Title, fName, new Rectangle(x, y, MoreBox.X - S(10) - x, S(26)), Theme.Text, Ux.L);
            bool ask = !one.Begun && one.Sub.Length > 0;
            Ux.Text(g, SubOf(one), fSub, new Rectangle(x, y + S(31), S(420) - x, S(18)), one.Error.Length > 0 ? Theme.Red : ask ? Theme.AccentText : Theme.Sub, Ux.L);
            if (one.Begun) Line(g, new RectangleF(S(20), y + S(58), S(400), S(4)), one.Part, one.Paused);
            if (waiting.Count > 0)
            {
                string more = allHere ? "The next press takes all " + (waiting.Count + 1) : "+" + waiting.Count + " waiting";
                Ux.Text(g, more, fLabel, new Rectangle(S(24), y + S(120), S(280), S(30)), Theme.Sub, Ux.L);
            }
        }

        void DrawPaste(Graphics g)
        {
            Ux.Text(g, "Ready for the next one", fName, new Rectangle(S(20), S(10), PinBox.X - S(30), S(22)), Theme.Text, Ux.L);
            var on = going.Where(x => !x.Finished).ToList();
            string say = on.Count > 0 ? (on.Count == 1 ? on[0].Name : on.Count + " downloads") + (Total(on) >= 0 ? " · " + (int)(Total(on) * 100) + "%" : "")
                : going.Count > 0 ? going[going.Count - 1].Name + " is " + Where(going[going.Count - 1]).Replace("In ", "in ") + (going[going.Count - 1].Say.Length > 0 ? ". " + going[going.Count - 1].Say : "") : "";
            Ux.Text(g, say, fSub, new Rectangle(S(20), S(33), PinBox.X - S(30), S(18)), Theme.Sub, Ux.L);
        }

        static double Total(List<One> them)
        {
            if (them.Count == 0) return -1;
            long size = them.Sum(x => x.Size);
            return them.Any(x => x.Size <= 0) ? them.Average(x => Math.Max(0, x.Part)) : size > 0 ? them.Sum(x => x.Have) / (double)size : -1;
        }
        string Where(One one) => "In " + QuickDl.Short(Path.GetDirectoryName(one.Landed) ?? "");

        void DrawBar(Graphics g)
        {
            var pic = new Rectangle(S(10), S(10), S(36), S(36));
            var one = going[going.Count - 1];
            if (going.Count == 1 && one.Pic != null) DrawPic(g, one, pic, pic.Height / 2f, true);
            else DrawIcon(g, going.Count == 1 ? one : null, pic, pic.Height / 2f, 18);
            int x = TextX;
            if (step == Step.Done)
            {
                int w = (buttons.Count > 0 ? buttons.Min(b => b.Left) : CrossBox.X) - S(6) - x;
                bool same = going.Select(o => Path.GetDirectoryName(o.Landed) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
                var said = going.FirstOrDefault(o => o.Say.Length > 0);
                Ux.Text(g, going.Count == 1 ? Where(one) : same ? going.Count + " " + Where(one).Replace("In ", "in ") : going.Count + " downloads done", fBar, new Rectangle(x, S(9), w, S(20)), Theme.Text, Ux.L);
                Ux.Text(g, said != null ? said.Say : going.Count == 1 ? Path.GetFileName(one.Landed) : string.Join(", ", going.Select(o => Path.GetFileName(o.Landed))), fPct, new Rectangle(x, S(29), w, S(17)), Theme.Sub, Ux.L);
                return;
            }
            int right = PauseBox.X - S(12);
            double part = going.Count == 1 ? one.Part : Total(going);
            bool still = going.All(o => o.Paused || o.Finished);
            string pct = part >= 0 ? (int)(part * 100) + "%" : "";
            string name = going.Count == 1 ? one.Name : going.Count + " downloads";
            if (going.Count == 1 && one.Main?.Held == true) pct = "Waiting"; else if (still) pct = "Paused";
            int pw = pct.Length > 0 ? Ux.Wide(pct, fPct) + S(10) : 0;
            Ux.Text(g, name, fBar, new Rectangle(x, S(11), right - x - pw, S(20)), Theme.Text, Ux.L);
            Ux.Text(g, pct, fPct, new Rectangle(right - pw, S(11), pw, S(20)), Theme.Sub, Ux.R);
            Line(g, new RectangleF(x, S(37), right - x, S(4)), part, still);
        }

        void Line(Graphics g, RectangleF r, double part, bool quiet)
        {
            Theme.Fill(g, r, Theme.Track, r.Height / 2);
            if (part > 0) Theme.Fill(g, new RectangleF(r.X, r.Y, Math.Max(r.Height, (float)(r.Width * part)), r.Height), quiet ? Theme.Dim : Theme.Accent, r.Height / 2);
        }

        void DrawIcon(Graphics g, One one, Rectangle r, float rad, float size)
        {
            Kind? k = one == null ? null : QuickDl.IsTorrent(one.Req) ? Kind.Folders : Classifier.ByExtension(one.Name);
            var c = k != null ? Theme.KindTint(k.Value) : Theme.Accent;
            Kit.Grad(g, r, rad, Color.FromArgb(74, c), Color.FromArgb(34, c), false);
            Icons.Draw(g, k != null ? Glyphs.Of(k.Value) : Glyphs.Of(Kind.Installers), r, k != null ? c : Theme.AccentText, S(size));
        }

        // whole in its box, or filling a small round one
        static void DrawPic(Graphics g, One one, Rectangle r, float rad, bool fill)
        {
            var b = one.Pic;
            float k = fill ? Math.Max(r.Width / (float)b.Width, r.Height / (float)b.Height) : Math.Min(r.Width / (float)b.Width, r.Height / (float)b.Height);
            float w = b.Width * k, h = b.Height * k;
            if (!fill) { Theme.Fill(g, r, Theme.Inner, rad); }
            if (one.Cut == null || one.Cut.Size != r.Size || one.CutRad != rad)
            {
                one.Cut?.Dispose();
                one.Cut = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb); one.CutRad = rad;
                using (var big = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    using (var q = Graphics.FromImage(big)) { q.InterpolationMode = InterpolationMode.HighQualityBicubic; q.PixelOffsetMode = PixelOffsetMode.HighQuality; q.DrawImage(b, (r.Width - w) / 2, (r.Height - h) / 2, w, h); }
                    using (var q = Graphics.FromImage(one.Cut)) using (var brush = new TextureBrush(big)) using (var path = Theme.Round(new RectangleF(0, 0, r.Width, r.Height), rad))
                    { q.SmoothingMode = SmoothingMode.AntiAlias; q.PixelOffsetMode = PixelOffsetMode.HighQuality; q.FillPath(brush, path); }
                }
            }
            RowThumbs.Draw(g, one.Cut, r, rad);
        }

        // ------------------------------------------------------------ tests
        public string StepForTest => step.ToString();
        public string NameForTest => cur?.Name ?? "";
        public string SubForTest => cur != null ? SubOf(cur) : "";
        public bool BegunForTest => cur != null && cur.Begun;
        public List<string> ButtonsForTest => buttons.Select(b => (b.Primary ? "*" : "") + b.Text).ToList();
        public void PressForTest(string which)
        {
            if (which == "x" || which == "pin" || which == "pause") Press(which);
            else if (which == "later") StartLater();
            else if (which.StartsWith("to:")) Pick(which.Substring(3));
            else if (which.StartsWith("name:")) { Rename(); box.Box.Text = which.Substring(5); EndRename(true); }
            else if (which == "high") SetPriority(cur, Downloads.High);
            else if (which == "remember") { remember = true; Go(Step.Pick); }
            else { var b = buttons.First(x => x.Text == which); b.Focus(); Click(b); }
        }
        static void Click(FlatBtn b) => typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(b, new object[] { EventArgs.Empty });
        public bool PinnedForTest => pinned;
        public bool BeatingForTest => beat.Enabled;
    }
}
