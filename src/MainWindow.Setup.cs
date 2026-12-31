using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Setup: seven screens in the window's own space, without the side menu. What is picked is held in a copy (SetupChoices)
    // until Finish; only the look is worn at once, and put back when it isn't kept. The same screens open one at a time
    // from Manage > Setup, with Save and Cancel.
    partial class MainWindow
    {
        SetupRun run;                        // null: Setup isn't open
        Settings Draft => LookOf;            // (a control of a screen that is going away may still ask)
        Settings LookOf => run != null ? run.C.St : st;   // whose look the window wears
        Panel setBody; PageKit setKit; SLabel setTitle, setSub, setSub2, setFoot; SetupArt setLogo, setDots;
        FlatBtn setBack, setNext; QuietBtn setSkip; string setNote;
        internal Setup.Doors SetupDoorsForTest;
        public SetupRun SetupForTest => run;
        public Panel SetupBodyForTest => setBody;
        public Control SetupPanelForTest => setup;
        public void SetupStepForTest(int step) => ToStep(step);

        // a press that builds the page again lets the click finish first
        void Later(Action act)
        {
            if (IsHandleCreated && !forTest) BeginInvoke((Action)(() => { try { if (!IsDisposed) act(); } catch (Exception ex) { Log.Crash(ex); } }));
            else act();
        }

        static SetupRun FirstRun()
        {
            var r = new SetupRun { C = new SetupChoices() };
            r.C.St.Types[Kind.Other].On = false;   // files of a type Refill doesn't know stay in Downloads until asked for
            return r;
        }

        void BuildSetup()
        {
            if (run == null && !HasRoot) run = FirstRun();
            NoMenu = run != null;
            setup = new SPanel { Bounds = Body, BackColor = Theme.Bg, Visible = false };
            setup.Resize += (o, e) => LayoutSetup();
            Controls.Add(setup);
            if (run != null) FillSetup();
        }

        // ------------------------------------------------------------ going from screen to screen
        void OpenSetup(string one)
        {
            run = new SetupRun { C = new SetupChoices(), Again = true, One = one, Step = one == null ? 1 : 0 };
            run.C.St.Zoom = st.Zoom;   // (a screen it had to be made smaller for)
            run.Enter();
            NoMenu = true;
            ShowSetup();
            ShowPage(page);
        }

        void ToStep(int step, bool fromReady = false)
        {
            run.Step = step; run.FromReady = fromReady;
            run.Enter();
            ShowSetup();
        }
        void ShowSetup()
        {
            FillSetup();
            if (Anim.Enabled && Visible && (!forTest || FadeForTest) && setup.Visible) PageFade.Over(this, setup, s);
            Invalidate(true);
            GlassUi.WakeAll();
        }

        void SetupNext()
        {
            string key = run.Page;
            if (Draft.Debrid.Length > 0 && Draft.DebridKey.Trim().Length == 0) Draft.Debrid = "";   // switched on, and no key given
            if (run.One != null) { FinishSetup(); return; }
            if (run.Step == SetupRun.Ready) { FinishSetup(); return; }
            run.Skipped.Remove(key); run.Passed.Add(key);
            ToStep(run.FromReady ? SetupRun.Ready : run.Step + 1);
        }
        void SetupSkip()
        {
            Undo();
            if (!run.Passed.Contains(run.Page)) run.Skipped.Add(run.Page);
            ToStep(run.Step + 1);
        }
        void SetupBack()
        {
            if (run.One != null) { LeaveSetup(); return; }
            if (run.Step == SetupRun.Look) Undo();   // the window looks as before again
            if (run.FromReady) { ToStep(SetupRun.Ready); return; }
            if (run.Again && run.Step == 1) { LeaveSetup(); return; }
            ToStep(run.Step == SetupRun.Ready && run.Quick ? SetupRun.Welcome : run.Step - 1);
        }
        // the screen's picks are thrown away
        void Undo()
        {
            var worn = (Draft.Theme, Draft.Accent, Draft.Zoom, Draft.Glass, Draft.GlassAccent, Draft.GlassLight, Draft.GlassCalm);
            run.Undo();
            if (worn != (Draft.Theme, Draft.Accent, Draft.Zoom, Draft.Glass, Draft.GlassAccent, Draft.GlassLight, Draft.GlassCalm)) WearLook(Draft);
        }
        void QuickSetup()
        {
            var was = Draft;
            run = FirstRun(); run.Quick = true;   // the usual choices, whatever was looked at before
            if (!SetupRun.SameLook(was, Draft)) WearLook(Draft);
            ToStep(SetupRun.Ready);
        }
        void RestoreFromSetup()
        {
            using (var d = new OpenFileDialog { Title = "Restore a Refill backup", Filter = "Refill backup (*.zip)|*.zip" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string err = Setup.Restore(d.FileName);
                if (err != null) DarkDialog.Tell(this, "Couldn't restore", err, s);
            }
        }

        void FinishSetup()
        {
            var c = run.C; bool first = !HasRoot;
            var left = SetupLeftOf(c.St);
            if (run.One != null) left.Remove(run.One);
            else if (first) { left = SetupRun.Keys.Where(run.Skipped.Contains).ToList(); left.Add(SetupRun.Extension); }
            else left.RemoveAll(run.Passed.Contains);
            c.St.SetupLeft = string.Join("|", left);
            string err = Setup.Finish(c, engine.Snap, out var notes, SetupDoorsForTest ?? (forTest ? new Setup.Doors
            {
                Startup = on => { }, Explorer = on => { }, Claude = on => null, Archives = (on, d) => null, Torrents = (on, d) => null, OpenWindowsPage = () => { }, Watch = () => { },
            } : null));
            if (err != null) { DarkDialog.Tell(this, "Can't use that folder", err, s); return; }
            st.TakeFrom(Settings.Load());   // as it was saved: with what the watcher or another window changed meanwhile
            EndSetup(first ? 0 : PSetup);
            if (notes.Count > 0) DarkDialog.Tell(this, "Saved, but not all of it worked", string.Join("\n", notes), s);
            TakeConvertInbox();   // what came in while it waited
        }
        void LeaveSetup() => EndSetup(PSetup);
        // every page is built again: any of them may show what was just changed
        void EndSetup(int to)
        {
            EndTry();
            run = null; NoMenu = false; page = to;
            WearLook(st);
        }

        // the window in this look, now. Kept nowhere
        void WearLook(Settings d) => Behind(() =>
        {
            var old = Theme.P; var oldAccent = Theme.Accent;
            d.ToGlass();
            Theme.SetAccent(d.Accent.Length > 0 && Theme.TryHex(d.Accent, out var c) ? c : Theme.DefaultAccent);
            Theme.SetMode(Theme.ParseMode(d.Theme));
            RethemeQuick(old, oldAccent);
            Theme.FreshIcons();
            BackColor = Theme.Bg;
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            Rebuild(Math.Min(Settings.ClampZoom(d.Zoom), MaxZoom()) / 100f * mon, false);
            SyncGlass();
        });

        // ------------------------------------------------------------ the frame round a screen
        PageRow SetRow(string glyph, string name, string note, params Control[] controls)
        {
            var row = kit.Row(name, note, controls);
            if (glyph != null) { row.Glyph = glyph; row.In = S(48); }
            return row;
        }
        // a button as wide as its words
        FlatBtn SetBtn(string text, Action act, bool primary = false)
        {
            var b = kit.Button(text, act, primary);
            b.Size = new Size(Ux.Wide(text, b.Font) + S(42), S(38));
            return b;
        }

        void FillSetup()
        {
            EndTry();
            setup.SuspendLayout();
            if (setBody != null && bars.TryGetValue(setBody, out var bar)) { bars.Remove(setBody); bar.Dispose(); }
            if (setBody != null) kits.Remove(setBody);
            foreach (Control c in setup.Controls.Cast<Control>().ToList()) { setup.Controls.Remove(c); DisposeTree(c); }
            setLogo = setDots = null; setBack = setNext = null; setSkip = null; setFoot = null; setExt = null; setLines = null; setFlow = null; setNote = null;

            string key = run.Page; bool welcome = run.One == null && run.Step == SetupRun.Welcome;
            SLabel Words(string t, Font f, Color c)
            {
                var l = new SLabel { Text = t, Font = f, ForeColor = c, BackColor = Theme.Bg, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter };
                l.Disposed += (o, e) => f.Dispose();
                setup.Controls.Add(l); return l;
            }
            var (title, sub) = welcome ? ("Welcome to Refill", "New downloads go into the right folder by themselves,\nand you can undo every move.")
                : key == "sorting" ? ("Where should files go?", "Finished downloads move into folders by type. Every move can be undone.")
                : key == "downloads" ? ("How do you want to download?", "Paste a link, a video page or a magnet, and Refill does the rest.")
                : key == "popups" ? ("Where should popups show?", "Pick a spot and how long they stay, then try a real one.")
                : key == "more" ? ("What else do you want?", "All optional. Pick what you will use.")
                : key == "look" ? ("Make it yours", "This window changes as you pick.")
                : key == SetupRun.Extension ? ("Connect your browser", "Then downloads you click there come to Refill.")
                : ("Ready to go", "Check it over. Press a line to change it.");
            if (welcome) setup.Controls.Add(setLogo = new SetupArt(s, "logo"));
            setTitle = Words(title, Theme.UiTitle(welcome ? 24f : 20f), Theme.Text);
            var said = sub.Split('\n');   // (the glass draws a label as one line)
            setSub = Words(said[0], Theme.Body(10f), Theme.Sub);
            setSub2 = said.Length > 1 ? Words(said[1], Theme.Body(10f), Theme.Sub) : null;

            setBody = new SPanel { BackColor = Theme.Bg, Size = new Size(S(648), S(400)) };
            setup.Controls.Add(setBody);
            kit = setKit = new PageKit(setBody, s, S(2) + (key == "sorting" ? S(77) : 0), note: 8.3f) { Lines = true, Pad = 6, Gap = welcome ? 10 : 12 }; kits[setBody] = kit;
            if (welcome) WelcomeScreen();
            else if (key == "sorting") SortingScreen();
            else if (key == "downloads") DownloadsScreen();
            else if (key == "popups") PopupsScreen();
            else if (key == "more") MoreScreen();
            else if (key == "look") LookScreen();
            else if (key == SetupRun.Extension) ExtensionRows();
            else ReadyScreen();
            if (setNote != null)
            {
                setFoot = Words(setNote, Theme.Body(9f), Theme.Sub);
                setup.Controls.Remove(setFoot); setBody.Controls.Add(setFoot);
            }
            var k = setKit;
            k.LaidOut += () =>
            {
                if (k != setKit || setBody == null || setBody.IsDisposed) return;
                var at = setBody.AutoScrollPosition;
                if (setFlow != null) setFlow.SetBounds(at.X, S(2) + at.Y, k.Width, S(65));
                if (setFoot != null) setFoot.SetBounds(at.X, k.Bottom - S(2) + at.Y, k.Width, S(22));
            };
            kit.Done();

            if (!welcome)
            {
                FlatBtn B(string t, bool main, Action act) { var b = SetBtn(t, () => Later(act), main); setup.Controls.Add(b); return b; }
                bool one = run.One != null, show = key == SetupRun.Extension;
                if (!show) setBack = B(one || run.Again && run.Step == 1 ? "Cancel" : "Back", false, SetupBack);
                if (!one && !run.FromReady && run.Step < SetupRun.Ready)
                {
                    setSkip = new QuietBtn(s, "Skip"); setSkip.Click += (o, e) => Later(SetupSkip);
                    setup.Controls.Add(setSkip);
                }
                setNext = B(show ? "Done" : one ? "Save" : run.Step == SetupRun.Ready ? "Finish" : "Next", true, show ? LeaveSetup : (Action)SetupNext);
                if (!one) setup.Controls.Add(setDots = new SetupArt(s, "dots") { Step = run.Step - 1 });
            }
            Slim(setBody);
            Ux.Dark(setBody);
            setup.ResumeLayout(true);
            LayoutSetup();
            if (run.Scroll > 0) setBody.AutoScrollPosition = new Point(0, (int)(run.Scroll * s));
        }

        void LayoutSetup()
        {
            if (setBody == null || setBody.IsDisposed || setTitle == null || setTitle.IsDisposed || !bars.TryGetValue(setBody, out var bar) || setup.Width < S(200)) return;
            int col = Math.Min(S(646), setup.Width - S(48)), x = (setup.Width - col) / 2, h = setup.Height, th = setTitle.Font.Height + S(4), sh = setSub.Font.Height + S(4);
            if (setLogo != null)
            {
                int logo = S(80), cards = setKit.Bottom + S(24), need = logo + S(12) + th + S(2) + 2 * sh + S(14) + cards, y = Math.Max(S(4), (h - need) * 2 / 5);
                setLogo.SetBounds((setup.Width - logo) / 2, y, logo, logo); y += logo + S(12);
                setTitle.SetBounds(x, y, col, th); y += th + S(2);
                setSub.SetBounds(x, y, col, sh); y += sh;
                setSub2.SetBounds(x, y, col, sh); y += sh + S(14);
                bar.Place(new Rectangle(x, y, col + S(2), Math.Max(S(60), h - y - S(4))));
                return;
            }
            int foot = h - S(64), top = S(5);
            setTitle.SetBounds(x, top, col, th); setSub.SetBounds(x, top + th, col, sh);
            int from = top + th + sh + S(12), edge = S(24);
            bar.Place(new Rectangle(x, from, col + S(2), Math.Max(S(60), foot - from)));
            int by = h - S(21) - setNext.Height;
            if (setBack != null) setBack.Location = new Point(edge - setBack.Inset, by);
            setNext.Location = new Point(setup.Width - edge - setNext.Width + setNext.Inset, by);
            if (setSkip != null) setSkip.Location = new Point(setNext.Left + setNext.Inset - S(12) - setSkip.Width, by);
            setDots?.SetBounds((setup.Width - S(140)) / 2, by + (setNext.Height - S(28)) / 2, S(140), S(28));
        }

        // ------------------------------------------------------------ 1 Welcome
        void WelcomeScreen()
        {
            kit.Section(null); kit.Bright();
            SetRow("\uE8FD", "Step by step", "Six short pages. You can skip any of them.", SetBtn("Start", () => Later(() => { run.Quick = false; ToStep(1); }), true));
            kit.Section(null);
            SetRow("\uF720", "Quick setup", "The usual choices. You see them all before anything starts.", SetBtn("Set it up", () => Later(QuickSetup)));
            kit.Section(null);
            SetRow("\uF729", "Restore a backup", "Brings back your settings, rules and history.", SetBtn("Pick a file", RestoreFromSetup));
            setNote = "Nothing is sorted or changed on this PC until you press Finish.";
        }

        // ------------------------------------------------------------ 2 Sorting
        SetupArt setFlow;
        static readonly (Kind kind, string file)[] setTypes =
        {
            (Kind.Images, "Holiday photo.jpg"), (Kind.Videos, "Holiday clip.mp4"), (Kind.Audio, "Song.mp3"), (Kind.Documents, "Report.pdf"),
            (Kind.Installers, "App setup.exe"), (Kind.Archives, "Photos.zip"), (Kind.Other, "Notes.abc"),
        };
        static string AfterText(double min) => min == 0 ? "right away" : "after " + WaitText(min);
        void ShowFlow()
        {
            int i = Array.FindIndex(setTypes, t => Draft.Types[t.kind].On); if (i < 0) i = 0;
            var (kind, file) = setTypes[i];
            setFlow.Off = !Draft.On; setFlow.File = file; setFlow.Glyph = Glyphs.Of(kind); setFlow.To = Draft.Name(kind);
            setFlow.Into = "In your " + QuickDl.Short(Draft.FilesRoot) + " folder"; setFlow.Pill = Draft.On ? AfterText(Draft.WaitMinutes) : "sorting is off";
            setFlow.Invalidate();
        }
        void SortingScreen()
        {
            setBody.Controls.Add(setFlow = new SetupArt(s, "flow"));   // over the card, on no card itself
            kit.Section(null);
            PageRow root = null;
            root = SetRow(Glyphs.Folder, "Files folder", Draft.FilesRoot, SetBtn("Change…", () =>
            {
                string f = FolderPicker.Pick(this, "Pick your files folder", Directory.Exists(Draft.FilesRoot) ? Draft.FilesRoot : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                if (f == null) return;
                if (!(HasRoot && Paths.Same(f, st.FilesRoot)) && !Allowed(f, out string why)) { DarkDialog.Tell(this, "Can't use that folder", why, s); return; }
                Draft.FilesRoot = Paths.Full(f); root.Note = Draft.FilesRoot; ShowFlow();
            }));
            root.Text.OneLine = true;
            var types = new Pills(s, setTypes.Select(t => Kinds.Label(t.kind)).ToArray()) { AccessibleName = "What to sort" };
            for (int i = 0; i < setTypes.Length; i++) types[i] = Draft.On && Draft.Types[setTypes[i].kind].On;
            var what = SetRow(null, "What to sort", null);
            void Say() { what.Note = Draft.On ? null : "Nothing is picked, so sorting is off."; ShowFlow(); }
            types.Toggled += i =>
            {
                Draft.On = Enumerable.Range(0, types.Items.Length).Any(k => types[k]);
                // all off turns sorting off and leaves the types as they are, for when it is turned on again
                if (Draft.On) for (int k = 0; k < types.Items.Length; k++)
                    {
                        var kind = setTypes[k].kind; bool on = types[k];
                        if (Draft.Types[kind].On == on) continue;
                        Draft.Types[kind].On = on;
                        if (kind == Kind.Images) Draft.Types[Kind.Logos].On = Draft.Types[Kind.PFPs].On = on;   // its folders inside
                    }
                Say();
            };
            kit.Wide(types).Joined = true;
            setNote = "Files already in Downloads stay where they are.";
            var waits = new List<double> { 0, 2, 10, 60 };
            if (!waits.Contains(Draft.WaitMinutes)) { waits.Add(Draft.WaitMinutes); waits.Sort(); }
            string Short(double m) => m == 0 ? "None" : m == 60 ? "1 hour" : m < 1 ? (int)Math.Round(m * 60) + " s" : m.ToString("0.#") + " min";
            SetRow("\uE81C", "Wait before moving", "So you can open a new file first.", Pick(s, waits.IndexOf(Draft.WaitMinutes), i => { Draft.WaitMinutes = waits[i]; ShowFlow(); }, waits.Select(Short).ToArray()));
            SetRow("\uF727", "Start with Windows", "Keeps sorting while this window is closed.", kit.Switch(Draft.StartWithWindows, v => Draft.StartWithWindows = v));
            Say();
        }

        // ------------------------------------------------------------ 3 Downloads
        void DownloadsScreen()
        {
            kit.Section(null);
            PageRow to = null;
            string Where() => Short(Draft.DownloadDir) + (Draft.WatchedFolders().Any(d => Paths.Same(d, Draft.DownloadDir)) ? "" : ". Refill doesn't sort that folder.");
            to = SetRow("\uE896", "Save to", Where(), SetBtn("Change…", () =>
            {
                string f = FolderPicker.Pick(this, "Save downloads to", Draft.DownloadDir);
                if (string.IsNullOrEmpty(f)) return;
                Draft.DlFolder = Paths.Same(f, Paths.Downloads) ? "" : f; to.Note = Where();
            }));
            SetRow("\uE8B7", "Ask each time", "A small window to rename it and pick a folder.", kit.Switch(Draft.DlQuick, v => Draft.DlQuick = v));
            var keys = new List<string> { "best", "1080", "720", "mp3", "ask" }; var words = new List<string> { "Best", "1080p", "720p", "Audio", "Ask" };
            if (Draft.VideoQuality == "480") { keys.Insert(3, "480"); words.Insert(3, "480p"); }
            var video = EnginePacks.Get("video"); var media = EnginePacks.Get("media");
            int mb = (EnginePacks.Ready(video) ? 0 : video.SizeMB) + (EnginePacks.Ready(media) ? 0 : media.SizeMB);
            if (mb > 0) setNote = "Video links need a " + mb + " MB pack. It downloads with your first one.";
            SetRow("\uF728", "Video quality", "For links like YouTube.",
                Pick(s, Math.Max(0, keys.IndexOf(Draft.VideoQuality)), i => Draft.VideoQuality = keys[i], words.ToArray()));
            string[] zips = { "ask", "always", "never" };
            SetRow("\uE7B8", "Unzip archives", "Into a folder beside the archive.", Pick(s, Math.Max(0, Array.IndexOf(zips, Draft.DlUnzipMode)), i => Draft.DlUnzipMode = zips[i], "Ask", "Always", "Never"));
            bool on = run.Debrid || Draft.Debrid.Length > 0;
            PageRow which = null, key = null;
            SetRow("\uF723", "I use TorBox or Real-Debrid", "Adds your key for faster downloads. Leave it off if you don't know it.", kit.Switch(on, v =>
            {
                run.Debrid = v; Draft.Debrid = !v ? "" : Draft.Debrid.Length > 0 ? Draft.Debrid : "torbox";
                kit.Together(() => { which.Visible = v; key.Visible = v; });
                if (v) setBody.ScrollControlIntoView(key.Text);
            }));
            const string Kept = "Kept encrypted, for your Windows account only.";
            which = SetRow(null, "Service", "Where your account is.", Pick(s, Draft.Debrid == "realdebrid" ? 1 : 0, i => { Draft.Debrid = i == 1 ? "realdebrid" : "torbox"; key.Note = Kept; }, "TorBox", "Real-Debrid"));
            var box = new DarkBox(s) { Size = new Size(S(220), S(36)) };
            box.Box.UseSystemPasswordChar = true; box.Box.Text = Draft.DebridKey;
            box.Box.HandleCreated += (o, e) => Ux.Cue(box.Box, "Your API key");
            FlatBtn test = null;
            box.Box.TextChanged += (o, e) => { Draft.DebridKey = box.Box.Text.Trim(); test.Enabled = Draft.DebridKey.Length > 0; key.Note = Kept; };
            test = SetBtn("Test", () =>
            {
                string prov = Draft.Debrid, k = Draft.DebridKey;
                test.Enabled = false; key.Note = "Asking " + DebridClient.ProviderDisplayName(prov) + "…";
                Task.Run(() => Downloads.Client.TestConnectionAsync(prov, k, System.Threading.CancellationToken.None).GetAwaiter().GetResult()).ContinueWith(t =>
                {
                    if (IsDisposed || test.IsDisposed || box.Box.Text.Trim() != k) return;
                    test.Enabled = true; var r = t.IsFaulted ? null : t.Result;
                    key.Note = r != null && r.IsOk ? DebridClient.ProviderDisplayName(prov) + " works." : "That didn't work: " + (r?.Message ?? t.Exception?.GetBaseException().Message ?? "no answer") + ".";
                }, UiTasks.Here);
            });
            test.Enabled = Draft.DebridKey.Length > 0;
            key = SetRow(null, "API key", Kept, box, test);
            which.In = key.In = S(48); which.Joined = key.Joined = true;
            SetRow("\uF722", "Catch copied links", "Copy a download link and Refill offers to get it.", kit.Switch(Draft.ClipCatch, v => Draft.ClipCatch = v));
            which.Visible = key.Visible = on;
        }

        // ------------------------------------------------------------ 5 More features
        // how the extras stand in Windows and in Claude now
        (bool archives, bool torrents, ClaudeLink.State claude) ExtrasNow()
        {
            bool real = !forTest || DefaultApp.FakeForTest != null;
            var tor = real ? DefaultApp.Now(Application.ExecutablePath) : (false, false, false);
            return (real && ArchiveShell.Opens(DefaultApp.Read) == ArchiveShell.Endings.Length, tor.Item1 && tor.Item2,
                forTest && ClaudeLink.LocalForTest == null ? ClaudeLink.State.NoClaude : ClaudeLink.Now(Application.ExecutablePath));
        }
        void MoreScreen()
        {
            var now = ExtrasNow();
            Control[] With(EnginePack p, bool from, Toggle t) => p == null || EnginePacks.Ready(p) ? new Control[] { t } : new Control[] { new SizeTag(s, p.SizeMB, from), t };
            // the converter gets each engine when a file first needs it: the smallest of the ones for pictures, videos and documents
            var first = new[] { "images", "media", "docs" }.Select(EnginePacks.Get).Where(p => p != null).OrderBy(p => p.SizeMB).FirstOrDefault();
            kit.Section(null);
            SetRow(Glyphs.Convert, "Converter", "Changes a file's type, also from Explorer's right-click menu.", With(first, true, kit.Switch(Draft.Cv.On, v => Draft.Cv.On = Draft.Cv.Explorer = v)));
            SetRow("\uE7B8", "Open archives", "Double-click a zip, 7z or rar to look inside. Windows asks you first.", With(EnginePacks.Get("archives"), false, kit.Switch(run.C.Archives ?? now.archives, v => run.C.Archives = v == now.archives ? (bool?)null : v)));
            SetRow("\uF724", "Open torrents", "Magnets and .torrent files. Windows asks you to confirm.", kit.Switch(run.C.Torrents ?? now.torrents, v => run.C.Torrents = v == now.torrents ? (bool?)null : v));
            bool claudeOn = now.claude == ClaudeLink.State.On, can = claudeOn || now.claude == ClaudeLink.State.Off;
            var cl = kit.Switch(run.C.Claude ?? claudeOn, v => run.C.Claude = v == claudeOn ? (bool?)null : v);
            cl.Enabled = can;
            SetRow("\uF725", "Let Claude manage your downloads", can ? "Found on this PC. Tell the Claude app “download this”." : ClaudeLink.Says(now.claude), cl);
            bool latestOn = FindSettings.Load().Latest;
            SetRow("\uE81C", "Latest files strip", "A key shows your newest files at the mouse.", kit.Switch(run.C.Latest ?? latestOn, v => run.C.Latest = v == latestOn ? (bool?)null : v));
            bool pickerOn = FindSettings.Load().Picker;
            SetRow("\uE8B7", "Bar under file windows", "Newest files and starred folders in other apps' Open windows.", kit.Switch(run.C.Picker ?? pickerOn, v => run.C.Picker = v == pickerOn ? (bool?)null : v));
            SetRow("\uF726", "Tray icon", "Closing the window keeps Refill by the clock.", kit.Switch(Draft.Tray, v => Draft.Tray = v));
            if (run.One == null) setNote = "Change any of them later in Manage, Setup.";
        }

        // ------------------------------------------------------------ 6 Look
        void LookScreen()
        {
            string LookNote() => !Draft.Glass || Draft.GlassAccent ? "For buttons and switches." : "For the light under the mouse.";
            void Wear() => Later(() => WearLook(Draft));   // the whole window is built again
            void Light() { Draft.ToGlass(); GlassUi.WakeAll(); RefreshAll(this); }
            kit.Section(null);
            SetRow(null, "Theme", "Dark grey, or pure black.", Pick(s, Theme.ParseMode(Draft.Theme) == ThemeMode.Oled ? 1 : 0, i => { Draft.Theme = Theme.ModeName(i == 1 ? ThemeMode.Oled : ThemeMode.Dark); Wear(); }, "Dark", "OLED"));
            var sw = new SwatchRow(s); sw.Width = S(30) * sw.Count;
            sw.Value = Draft.Accent.Length > 0 && Theme.TryHex(Draft.Accent, out var cur) ? cur : Theme.DefaultAccent;
            PageRow accent = null;
            sw.Picked += c =>
            {
                var old = Theme.Accent;
                Draft.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                Theme.SetAccent(c); RethemeQuick(Theme.P, old); Theme.FreshIcons(); RefreshAll(this);
            };
            accent = SetRow(null, "Accent colour", LookNote(), sw);
            SetRow(null, "Text size", "How big words and buttons are.", Pick(s, TextSizeIndex(Draft.Zoom), i => { Draft.Zoom = Math.Min(Settings.TextSizes[i], MaxZoom()); Wear(); }, "Small", "Normal", "Bigger", "Biggest"));
            SetRow(null, "Liquid glass", "Clear menus and buttons. Off is flat and lighter on your PC.", kit.Switch(Draft.Glass, v => { Draft.Glass = v; Wear(); }));
            if (!Draft.Glass) return;
            SetRow(null, "Accent colour on the glass", "Off: buttons and switches stay white.", kit.Switch(Draft.GlassAccent, v => { Draft.GlassAccent = v; Light(); Theme.FreshIcons(); accent.Note = LookNote(); }));
            string[] lights = { "soft", "accent", "lens" };
            SetRow(null, "Under the mouse", "What follows the mouse over buttons.", Pick(s, Math.Max(0, Array.IndexOf(lights, Draft.GlassLight)), i => { Draft.GlassLight = lights[i]; Light(); accent.Note = LookNote(); }, "Soft light", "Accent light", "Clear lens"));
            SetRow(null, "Motion", "Lively springs into place, Calm slides.", Pick(s, Draft.GlassCalm ? 1 : 0, i => { Draft.GlassCalm = i == 1; Light(); }, "Lively", "Calm"));
        }

        // ------------------------------------------------------------ 7 Ready
        SetupLines setLines; PageRow setExt; bool extSeen; string extBrowser = "";
        void ReadyScreen()
        {
            kit.Section(null);
            setLines = new SetupLines(s);
            var now = ExtrasNow();
            foreach (var it in setLines.Items) it.Says = run.Skipped.Contains(it.Key) ? "Skipped. " + SetupSays(it.Key, Draft, run.C, now) : SetupSays(it.Key, Draft, run.C, now);
            setLines.Picked += k => Later(() => ToStep(Array.IndexOf(SetupRun.Keys, k) + 1, true));
            kit.Wide(setLines);
            ExtensionRows();
            if (!extSeen && !run.Again) setNote = "You can do this one later too. It waits in Manage, Setup.";
        }
        void ExtensionRows()
        {
            LookForExtension();
            kit.Section(null);
            setExt = SetRow("\uF722", run.One == null && !extSeen ? "Last one: your browser" : "Browser extension", "", SetBtn("Get the extension", () =>
            {
                if (!forTest) Watcher.EnsureRunning();   // it is what the extension talks to; nothing is sorted before Finish
                GetExtension();
            }));
            if (!extSeen) kit.Wide(new SetupArt(s, "steps") { Height = S(88) }).Joined = true;
            ShowExt();
        }
        void ShowExt()
        {
            if (setExt == null || setExt.Text.IsDisposed) return;
            setExt.Note = extSeen ? "Connected to " + extBrowser + "." : "Not connected yet. This line changes by itself when it is.";
        }
        bool LookForExtension()
        {
            bool was = extSeen;
            extSeen = LocalApi.LastSeen(out var b, out _) && st.DlBrowser; extBrowser = b;
            return was != extSeen;
        }

        // one line with what is picked on a screen
        string SetupSays(string key, Settings d, SetupChoices c, (bool archives, bool torrents, ClaudeLink.State claude) now)
        {
            switch (key)
            {
                case "sorting": { int n = setTypes.Count(t => d.Types[t.kind].On); return !d.On ? "Off" : n + (n == 1 ? " type into " : " types into ") + Short(d.FilesRoot) + ", " + AfterText(d.WaitMinutes); }
                case "downloads":
                    {
                        string v = d.VideoQuality == "mp3" ? "Videos as audio" : d.VideoQuality == "ask" ? "Asks for video quality" : d.VideoQuality == "best" ? "Best video quality" : "Videos in " + d.VideoQuality + "p";
                        return v + (d.DlQuick ? ", asks where to save" : ", saves to " + QuickDl.Short(d.DownloadDir));
                    }
                case "popups":
                    {
                        if (!d.Popups && !d.DlNotify && !d.DlFailed) return "Off";
                        var it = d.Pop["move"];
                        return d.Pop.Values.Any(p => p.Spot != it.Spot) ? "Each has its own place" : PopupsCard.SpotName(it.Spot) + ", " + PopupsCard.StayName(it.Seconds);
                    }
                case "more":
                    {
                        var on = new List<string>();
                        if (d.Cv.On) on.Add("Converter");
                        if (c?.Archives ?? now.archives) on.Add("Archives");
                        if (c?.Torrents ?? now.torrents) on.Add("Torrents");
                        if (c?.Claude ?? now.claude == ClaudeLink.State.On) on.Add("Claude");
                        if (c?.Latest ?? FindSettings.Load().Latest) on.Add("Latest files");
                        if (c?.Picker ?? FindSettings.Load().Picker) on.Add("File bar");
                        if (d.Tray) on.Add("Tray icon");
                        string all = string.Join(", ", on); return all.Length == 0 ? "All off" : all[0] + all.Substring(1).Replace("Archives", "archives").Replace("Torrents", "torrents").Replace("Latest", "latest").Replace("File bar", "file bar").Replace("Tray", "tray");
                    }
                default:
                    return (Theme.ParseMode(d.Theme) == ThemeMode.Oled ? "OLED" : "Dark") + ", " + (!d.Glass ? "flat" : "glass, " + (d.GlassLight == "accent" ? "accent light" : d.GlassLight == "lens" ? "clear lens" : "soft light"))
                        + ", " + new[] { "small", "normal", "bigger", "biggest" }[TextSizeIndex(d.Zoom)] + " text";
            }
        }

        // ------------------------------------------------------------ Manage > Setup
        static string Holds(string key) => key == "sorting" ? "your folder, types and wait" : key == "downloads" ? "where to save, video quality" : key == "popups" ? "where they show, how long" : key == "more" ? "converter, archives, torrents" : "theme, text size, glass";
        SetupLines manLines; PageKit manKit; PageRow manSet; readonly Dictionary<string, PageRow> manLeft = new Dictionary<string, PageRow>();
        public SetupLines ManageLinesForTest => manLines;
        public int SetupCountForTest => SetupCount;
        public IEnumerable<string> SetupLeftForTest => manLeft.Where(x => x.Value.Visible).Select(x => x.Key);

        static List<string> SetupLeftOf(Settings d) => d.SetupLeft.Split('|').Where(x => x.Length > 0).ToList();
        IEnumerable<string> LeftNow => SetupLeftOf(st).Where(k => k != SetupRun.Extension || !extSeen);
        int SetupCount => LeftNow.Count();

        void BuildSetupPage()
        {
            var p = NewPage("Setup", "The important things in one place. Press a line to change it.", out _);
            kit = manKit = new PageKit(p, s, S(76), note: 8.3f) { Lines = true, TitlesAbove = true, Pad = 6, Gap = 14 }; kits[p] = kit;
            curSec = "setup"; manLeft.Clear();
            kit.Section("Left to do"); kit.Bright();
            foreach (var key in new[] { SetupRun.Extension }.Concat(SetupRun.Keys))
            {
                bool ext = key == SetupRun.Extension;
                var no = new QuietBtn(s, "Not needed");
                no.Click += (o, e) => { st.SetupLeft = string.Join("|", SetupLeftOf(st).Where(k => k != key)); Save(false); ShowSetupPage(); };
                manLeft[key] = SetRow(SetupRun.Glyph(key), ext ? "Add the browser extension" : SetupRun.Name(key), ext ? "So downloads from Chrome or Edge come here." : "You skipped this one: " + Holds(key) + ".",
                    no, SetBtn(ext ? "Show me how" : "Choose", () => Later(() => OpenSetup(key)), ext));
            }
            kit.Section("Set up");
            manLines = new SetupLines(s, 59);
            manLines.Picked += k => Later(() => OpenSetup(k));
            manSet = kit.Wide(manLines);
            void Find(string label, string words) { Reg(label, "", manLines); entries[entries.Count - 1].Hidden = words; }
            Find("Popups", "notify notification corner spot undo popup position place seconds time stay after a move download finished failed copied link");
            Find("Several downloads at once", "popup notify batch summary");
            Find("Popup screen", "monitor display screen popup download window");
            if (st.Glass) Find("Under the mouse", "light glow lens hover pointer accent light");
            kit.Section(null);
            const string againNote = "From the first screen, with your choices already filled in.";
            var again = SetRow("\uF729", "Run setup again", againNote, SetBtn("Start", () => Later(() => OpenSetup(null))));
            Reg("Run setup again", againNote, again.Text);
            entries[entries.Count - 1].Hidden = "setup browser extension chrome edge brave welcome wizard start over";
            kit.Done();
            Slim(p);
            Ux.Dark(p);
            LookForExtension();
            if (run == null) ShowSetupPage();
        }

        void ShowSetupPage()
        {
            LookForExtension();
            var left = LeftNow.ToList(); var now = ExtrasNow();
            manKit.Together(() => { foreach (var x in manLeft) x.Value.Visible = left.Contains(x.Key); manSet.Visible = left.Count(SetupRun.Keys.Contains) < SetupRun.Keys.Length; });
            manLines.Set(SetupRun.Keys.Where(k => !left.Contains(k)));
            foreach (var it in manLines.Items) { it.Done = true; it.Says = SetupSays(it.Key, st, null, now); }
            manLines.Invalidate();
            Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));   // the number beside it
        }

        // the extension called in for the first time: its line and the number change by themselves
        void TickSetup()
        {
            if (run == null && !SetupLeftOf(st).Contains(SetupRun.Extension) || !LookForExtension()) return;
            if (run != null) ShowExt(); else if (page == PSetup) ShowSetupPage(); else Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
        }

        // how many things are left, small, on the Setup row, and on Manage while it is closed
        void DrawSetupCount(Graphics g, int row, Rectangle r, double open)
        {
            if (row != PSetup && (row != ManageRow || ManageOpen)) return;
            int n = SetupCount;
            if (n == 0) return;
            if (open < .5) { float d = S(6); Kit.Dot(g, Theme.AccentText, r.Right - S(10), r.Y + S(4), d, d); return; }
            float w = S(18), h = S(18);
            var b = new RectangleF(r.Right - (row == ManageRow ? S(26) : S(8)) - w, r.Y + (r.Height - h) / 2f, w, h);
            Kit.Fill(g, b, h / 2, Theme.Accent); Kit.Label(g, n.ToString(), fVer, b, Theme.Ink, Ux.C);
        }
    }
}
