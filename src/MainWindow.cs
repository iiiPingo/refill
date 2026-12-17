using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Refill
{
    partial class MainWindow : Form
    {
        readonly Settings st;
        readonly History hist;
        readonly Engine engine;
        float s, dpi = 1f;   // s = the screen's DPI scale × Settings > Zoom
        readonly string[] pages = { "Home", "Downloads", "Folders", "Gallery", "Stats", "Rules", "Clean up", "Left alone", "History", "Settings", "Convert" };
        readonly string[] navGlyphs = { Glyphs.Home, DlGlyph.Down, Glyphs.Folder, Glyphs.Gallery, Glyphs.Stats, Glyphs.Rules, Glyphs.Clean, Glyphs.Left, Glyphs.History, Glyphs.Settings, Glyphs.Convert };
        readonly List<Panel> pagePanels = new List<Panel>();
        Font fBody, fSmall, fTitle, fNav, fH2, fNavIcon, fLogoText, fCode, fVer;
        readonly Timer timer;
        int page, hoverNav = -1, seenVersion = -1, ticks;
        bool busy;

        // Home
        BigSwitch power; Label homeSub, todayLbl, recentLbl; FolderCards cards; MoveList recent; FlatBtn resumeBtn, sortFolderBtn, homeViewBtn;
        // History
        DarkBox search; MoveList list; Label histSub; FlatBtn undoTodayBtn;
        // Folders
        Panel foldersPage;
        readonly Dictionary<Panel, OverlayScroll> bars = new Dictionary<Panel, OverlayScroll>();
        // a scrolling page gets a slim overlay bar at the window's edge in place of the white Windows one
        void Slim(Panel p) { p.AutoScroll = true; var b = new OverlayScroll(p, s); bars[p] = b; b.Place(Content); }
        public Panel PageForTest(int page) => pagePanels[page];
        public Rectangle ContentForTest => ContentFor(ClientSize);
        public bool NamesToggleForTest => namesT != null && namesT.On;
        public OverlayScroll BarForTest(int page) => bars.TryGetValue(pagePanels[page], out var b) ? b : null;
        // Settings
        Label waitVal, pauseLbl, zoomVal; Toggle startT, trayT, popT, autoT, smoothT, namesT, extPlayerT; Segmented undoPick; Control zoomRow;
        // first run
        Panel setup;

        int S(float v) => (int)Math.Round(v * s);
        // the side menu: full (icons and names) or folded to icons only (the button at its foot, or Settings)
        int NavFull => S(168);   // DrinkUIKit's sidebar: 168 open, 52 folded
        int NavSlim => S(52);
        int? navAnim;   // the width while it slides open or shut
        int NavW => navAnim ?? (st.NavFold ? NavSlim : NavFull);
        bool NavNarrow => NavW < S(130);
        int W => S(880);
        int H => S(660);
        Rectangle Content => ContentFor(new Size(W, H));
        Rectangle ContentFor(Size client) => new Rectangle(NavW + S(28), S(22), client.Width - NavW - S(52), client.Height - S(44));
        bool SetUp => !string.IsNullOrWhiteSpace(st.FilesRoot);

        public MainWindow(Settings settings, History history, Snapshot snap)
        {
            st = settings;
            hist = history;
            Ux.Smooth = st.Smooth;
            engine = new Engine(st, hist, snap) { UnfinishedDownload = p => Downloads.IsUnfinished(p) || Fdm.IsUnfinished(p), KeptDownload = p => Downloads.IsKept(p), PickedFor = p => DlSortTo.For(p) };
            Text = "Refill";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            using (var g = CreateGraphics()) dpi = g.DpiX / 96f;
            mon = MonitorFactor(Native.WindowDpi(Handle), dpi * 96f);
            st.Zoom = Math.Min(Settings.ClampZoom(st.Zoom), MaxZoom());
            Theme.Zoom = st.Zoom / 100f * mon;
            s = dpi * Theme.Zoom;
            ClientSize = new Size(W, H);
            BuildUi();
            HookDrop(this);
            ShowPage(0);

            timer = new Timer { Interval = 2000 };
            timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } };
            timer.Start();
        }

        // ------------------------------------------------------------ window chrome
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            HookZoomWheel();
            try
            {
                Theme.ApplyTitleBar(Handle);   // dark / OLED / light caption (Win11)
                // no icon in the title bar (the nav already shows the logo); taskbar and Alt+Tab keep it
                var o = new Native.WTA_OPTIONS { Flags = 0x2, Mask = 0x2 };   // WTNCA_NODRAWICON
                Native.SetWindowThemeAttribute(Handle, 1, ref o, (uint)System.Runtime.InteropServices.Marshal.SizeOf(o));
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_SHOW && m.Msg != 0)
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Show(); Activate();
                try { Native.SetForegroundWindow(Handle); } catch { }
                TakeConvertInbox();
                return;
            }
            if (m.Msg == Native.WM_EXIT && m.Msg != 0) { exiting = true; Close(); return; }
            if (m.Msg == Native.WM_CHANGED && m.Msg != 0) { PickUpPause(); RefreshMoves(true); return; }
            if (m.Msg == Native.WM_MBTHEME && m.Msg != 0) { if (!forTest) TakeOutsideTheme(Settings.Load()); return; }
            if (m.Msg == Native.WM_DPICHANGED)
            {
                // moved to a screen with another scale (or the scale was changed): Windows says the new DPI and the window's
                // new spot and size; everything is built once at the new size, crisp, in place of a stretched picture
                try
                {
                    var r = (Native.Rect)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(Native.Rect));
                    OnDpiChanged((int)((long)m.WParam & 0xFFFF), Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                }
                catch (Exception ex) { Log.Crash(ex); }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        void BuildUi()
        {
            fBody = Theme.Ui(10f);
            fSmall = Theme.Ui(9f);
            fTitle = Theme.UiTitle(15f);
            fH2 = Theme.UiSemi(10.5f);
            fNav = Theme.Ui(10.5f);
            fNavIcon = Theme.SymbolFont(11f);
            fLogoText = Theme.UiTitle(13f);
            fVer = Theme.Ui(8.75f);   // the kit's 10.5 px version line
            fCode = Theme.UiSemi(10f);

            BuildHome();        // the order here is the sidebar's order
            BuildDownloads();
            BuildFolders();
            BuildGallery();
            BuildStats();
            BuildRules();
            BuildCleanup();
            BuildLeft();
            BuildHistory();
            BuildSettings();
            BuildConvert();     // page 10, shown above Settings (NavSlot) only when the converter is on
            BuildSetup();
            LayoutPages();
        }

        // pages are built at the design size (W × H) and then stretched to the real window, so their anchors work out
        // the pages follow the window (the slim scroll bars need their page's spot, so this does it rather than the anchors)
        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            if (pagePanels.Count > 0) try { LayoutPages(); } catch (Exception ex) { Log.Crash(ex); }
            Invalidate(true);   // the page's gradient is drawn for the window's size, so every child takes the new one
        }

        // 2.0.2: asking for a client size below the smallest window. Windows keeps the window at its minimum size, but
        // WinForms still records the asked-for size as ClientSize (1 x 1, say) until the next resize, so the pages were
        // laid out 0 pixels wide and every button sat off the page. Asking for less than the minimum now gets the minimum.
        protected override void SetClientSizeCore(int x, int y)
        {
            if (WindowState == FormWindowState.Normal && s > 0)
            {
                var m = MinClient(s);
                x = Math.Max(x, m.Width);
                y = Math.Max(y, m.Height);
            }
            base.SetClientSizeCore(x, y);
            // and if Windows still gave a different size (a screen-size limit), take the real one from the window
            if (IsHandleCreated) try { UpdateBounds(); } catch (Exception ex) { Log.Crash(ex); }
        }

        void LayoutPages(bool all = true)
        {
            var c = ContentFor(ClientSize);
            foreach (var p in pagePanels)
            {
                if (!all && !p.Visible) continue;   // while the menu slides, only the page in view moves
                if (bars.TryGetValue(p, out var bar)) bar.Place(pagePanels.Count > SettingsPage && p == pagePanels[SettingsPage] ? SettingsColumn(c) : c);
                else p.Bounds = c;
            }
            if (setup != null) setup.Bounds = c;
        }

        // ------------------------------------------------------------ zoom (Ctrl + wheel, Ctrl + / Ctrl -, Ctrl + 0, Settings > Zoom)
        Size MinClient(float scale) => new Size((int)Math.Round(780 * scale), (int)Math.Round(520 * scale));

        // the biggest zoom whose smallest window still fits on this screen
        int MaxZoom()
        {
            var wa = Screen.FromControl(this).WorkingArea;
            var frame = SizeFromClientSize(Size.Empty);
            int best = Settings.ZoomSteps[0];
            foreach (int z in Settings.ZoomSteps)
            {
                var m = MinClient(dpi * mon * z / 100f);
                if (m.Width + frame.Width <= wa.Width && m.Height + frame.Height <= wa.Height) best = z;
            }
            return Math.Max(100, best);
        }

        public int ZoomPercent => st.Zoom;

        public void StepZoom(int dir)
        {
            var steps = Settings.ZoomSteps;
            int i = Array.IndexOf(steps, st.Zoom);
            if (i < 0) i = Array.FindIndex(steps, v => v >= st.Zoom);
            if (i < 0) i = steps.Length - 1;
            else if (dir > 0 && steps[i] > st.Zoom) i--;   // between two steps: + goes to the next one up
            SetZoom(steps[Math.Max(0, Math.Min(steps.Length - 1, i + dir))]);
        }

        public void SetZoom(int pct)
        {
            pct = Math.Min(Settings.ClampZoom(pct), MaxZoom());
            if (pct == st.Zoom) return;
            st.Zoom = pct;
            if (zoomVal != null) zoomVal.Text = pct + "%";
            Save(false);   // the watcher has no window to zoom
            if (zoomPending) return;   // a fast wheel: one rebuild for the whole burst
            zoomPending = true;
            if (IsHandleCreated && !forTest) BeginInvoke((Action)(() => { try { ApplyZoom(); } catch (Exception ex) { Log.Crash(ex); } }));
            else ApplyZoom();
        }
        bool zoomPending;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        static void DisposeTree(Control c)
        {
            foreach (Control k in c.Controls.Cast<Control>().ToList()) DisposeTree(k);
            try { c.Dispose(); } catch (Exception ex) { Log.Crash(ex); }   // disposing leaves first; never let one control stop the rebuild
        }

        void ApplyZoom()
        {
            zoomPending = false;
            float z = st.Zoom / 100f * mon;
            if (Math.Abs(z - Theme.Zoom) < 0.001f) return;
            Rebuild(z, false);
        }

        // throw the pages away and build them again (zoom and theme changes); keeps search text, page and Gallery filter
        void Rebuild(float z, bool themeInView)
        {
            bool redraw = IsHandleCreated && Visible;
            if (redraw) SendMessage(Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);   // WM_SETREDRAW off: no half-built frames
            try
            {
                SuspendLayout();
                string q = search?.Box.Text ?? "";
                bool onSettings = page == SettingsPage;
                foreach (var b in bars.Values) { Controls.Remove(b); b.Dispose(); }
                bars.Clear();
                foreach (var p in pagePanels) { Controls.Remove(p); DisposeTree(p); }
                if (setup != null) { Controls.Remove(setup); DisposeTree(setup); setup = null; }
                pagePanels.Clear(); galleryChips.Clear(); chipText.Clear(); foreach (var f in chipFont.Values) f.Dispose(); chipFont.Clear(); chipRow = null; pourChip = null;
                if (!scanning) suggestions = null;
                foreach (var f in new[] { fBody, fSmall, fTitle, fNav, fH2, fNavIcon, fLogoText, fCode, fVer }) f?.Dispose();

                Theme.Zoom = z;
                s = dpi * z;
                var min = SizeFromClientSize(MinClient(s));
                MinimumSize = min;
                if (WindowState == FormWindowState.Normal && (Width < min.Width || Height < min.Height))
                {
                    // zooming in on a small window: grow it, keeping it on screen
                    var wa = Screen.FromControl(this).WorkingArea;
                    var b = new Rectangle(Left, Top, Math.Max(Width, min.Width), Math.Max(Height, min.Height));
                    b.X = Math.Max(wa.Left, Math.Min(b.X, wa.Right - b.Width));
                    b.Y = Math.Max(wa.Top, Math.Min(b.Y, wa.Bottom - b.Height));
                    Bounds = b;
                }
                BuildUi();
                foreach (var p in pagePanels) HookDrop(p);
                HookDrop(setup);
                search.Box.Text = q;
                ResumeLayout(true);
                ShowPage(page);
                var keep = themeInView ? themeRow : zoomRow;   // the row just used, built again
                if (onSettings && keep != null) pagePanels[page].ScrollControlIntoView(keep);
                if (player != null) { player.BackColor = Theme.Bg; player.Bounds = ClientRectangle; player.Rescale(s); player.BringToFront(); }
            }
            finally
            {
                if (redraw) { SendMessage(Handle, 0x000B, (IntPtr)1, IntPtr.Zero); Refresh(); }
            }
        }

        // ------------------------------------------------------------ screens with different scales (per-monitor DPI)
        // mon: the screen's scale against the scale Windows draws text at for Refill (the main screen's when Refill started).
        // It goes into Theme.Zoom with the zoom picked in Settings, so text and sizes follow the screen the window is on
        float mon = 1f;
        bool restoring;   // putting the window back where it was last time: its saved size already suits that screen
        public static float MonitorFactor(int windowDpi, float textDpi) => windowDpi <= 0 || textDpi <= 0 ? 1f : Math.Max(0.5f, Math.Min(4f, windowDpi / textDpi));
        public float MonitorFactorForTest => mon;
        public float ScaleForTest => s;
        public void DpiChangedForTest(int newDpi, Rectangle? suggested) => OnDpiChanged(newDpi, suggested);

        void OnDpiChanged(int newDpi, Rectangle? suggested)
        {
            float textDpi = dpi * 96f;
            if (!forTest) using (var g = CreateGraphics()) textDpi = g.DpiX;
            float now = MonitorFactor(newDpi, textDpi);
            dpi = textDpi / 96f;
            float was = mon;
            bool redraw = IsHandleCreated && Visible;
            if (redraw) SendMessage(Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);   // one clean frame at the end, nothing half drawn
            try
            {
                if (suggested.HasValue && !restoring && WindowState == FormWindowState.Normal && suggested.Value.Width > 0 && suggested.Value.Height > 0)
                {
                    MinimumSize = Size.Empty;
                    Bounds = suggested.Value;   // the same size on the new screen, as Windows works it out
                }
                // a denser screen: the zoom picked in Settings may no longer fit there, so it steps down as SetZoom would
                mon = now;
                int cap = MaxZoom();
                if (st.Zoom > cap) { st.Zoom = cap; if (zoomVal != null) zoomVal.Text = cap + "%"; }
                if (Math.Abs(now - was) > 0.001f || Math.Abs(st.Zoom / 100f * now - Theme.Zoom) > 0.001f)
                {
                    Rebuild(st.Zoom / 100f * mon, false);
                    redraw = false;   // the rebuild drew it
                }
                else MinimumSize = SizeFromClientSize(MinClient(s));
            }
            finally
            {
                if (redraw) { SendMessage(Handle, 0x000B, (IntPtr)1, IntPtr.Zero); Refresh(); }
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            MinimumSize = SizeFromClientSize(MinClient(s));
            var p = (st.Window ?? "").Split(',');
            if (p.Length == 4 && p.All(x => int.TryParse(x, out _)))
            {
                var v = p.Select(int.Parse).ToArray();
                var r = new Rectangle(v[0], v[1], Math.Abs(v[2]), Math.Abs(v[3]));
                if (Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(r.X, r.Y, Math.Min(r.Width, 200), 60))))
                {
                    StartPosition = FormStartPosition.Manual;
                    restoring = true;
                    try { Bounds = r; } finally { restoring = false; }
                }
                if (v[2] < 0) WindowState = FormWindowState.Maximized;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            timer.Stop();
            moveNote?.Dispose(); moveNote = null;
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            bool max = WindowState == FormWindowState.Maximized;
            st.Window = b.X + "," + b.Y + "," + (max ? -b.Width : b.Width) + "," + (max ? -b.Height : b.Height);
            NoteScreen(false);
            Save(false);
            if (SetUp && !forTest && !exiting) Watcher.EnsureRunning();   // closing the window leaves the hidden watcher sorting
        }

        // which screen Refill was last on: the Quick Download window opens there
        void NoteScreen(bool save)
        {
            if (forTest || WindowState == FormWindowState.Minimized) return;
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            string at = QuickDl.FormatPos(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
            string name = "";
            try { name = QuickDl.CleanScreenName(Screen.FromHandle(Handle).DeviceName); } catch { }
            if (at == st.MainScreenAt && name == st.MainScreenName) return;
            st.MainScreenAt = at; st.MainScreenName = name;
            if (!save) return;
            // only these two: the rest of this window's settings may be older than what another Refill window saved
            try { var f = Settings.Load(); f.MainScreenAt = at; f.MainScreenName = name; f.Save(); } catch (Exception ex) { Log.Crash(ex); }
        }

        // moved without a drag (Win+Shift+arrow, a snap, a screen change): noted once it settles
        Timer moveNote;
        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (forTest || !IsHandleCreated || !Visible) return;
            if (moveNote == null) { moveNote = new Timer { Interval = 800 }; moveNote.Tick += (o, a) => { moveNote.Stop(); try { NoteScreen(true); } catch { } }; }
            moveNote.Stop(); moveNote.Start();
        }
        protected override void OnResizeEnd(EventArgs e) { base.OnResizeEnd(e); try { NoteScreen(true); } catch { } }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                // opened on a screen with another scale than the one it was made on: build it for that screen
                int wd = forTest ? 0 : Native.WindowDpi(Handle);
                if (wd > 0 && Math.Abs(MonitorFactor(wd, dpi * 96f) - mon) > 0.001f) OnDpiChanged(wd, null);
                NoteScreen(true);
                TakeConvertInbox();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public bool forTest;
        public bool FadeForTest;   // tests: page changes fade as on a real screen
        bool exiting;   // "Refill.exe --exit": close everything, don't restart the watcher   // the offscreen render never starts processes or touches the Run key

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode == Keys.F && SetUp) { ShowPage(PHistory); search.Box.Focus(); e.Handled = true; }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D9 && SetUp) { ShowPage(e.KeyCode - Keys.D1); e.Handled = true; }
        }

        void Save(bool tell = true)
        {
            try { st.Save(); } catch (Exception ex) { Log.Crash(ex); }
            if (tell) try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero); } catch { }   // the watcher reloads
        }

        void Tick()
        {
            hist.Refresh();
            bool changed = hist.Version != seenVersion;
            RefreshMoves(false);
            if (++ticks % 5 == 0 && page == 0) RefreshCards();
            if (SetUp) TickPages(changed);
            if (st.PausedUntil != DateTime.MinValue && st.PausedUntil != DateTime.MaxValue && st.PausedUntil <= DateTime.UtcNow)
            {
                st.PausedUntil = DateTime.MinValue;
                Save();
                RefreshStatus();
            }
        }

        // ------------------------------------------------------------ helpers
        Panel NewPage(string title, string subtitle, out Label sub)
        {
            var c = Content;
            var p = new SPanel { Location = c.Location, Size = c.Size, BackColor = Theme.Bg, Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(new SLabel { Text = title, Font = fTitle, ForeColor = Theme.Text, AutoSize = true, Location = new Point(0, 0), BackColor = Theme.Bg, UseMnemonic = false });
            sub = new SLabel { Text = subtitle ?? "", Font = fSmall, ForeColor = Theme.Sub, AutoSize = false, Size = new Size(c.Width, S(28)), Location = new Point(0, S(39)), AutoEllipsis = true, BackColor = Theme.Bg, UseMnemonic = false, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(sub);
            Controls.Add(p);
            pagePanels.Add(p);
            return p;
        }

        Label Lbl(Control p, string text, int x, int y, int w, int h, Color? color = null, Font f = null, bool stretch = true)
        {
            var l = new SLabel { Text = text, Font = f ?? fBody, ForeColor = color ?? Theme.Text, BackColor = Theme.Bg, AutoSize = false, Location = new Point(x, y), Size = new Size(w, h), UseMnemonic = false, AutoEllipsis = true };
            l.Anchor = stretch ? AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Top | AnchorStyles.Left;
            p.Controls.Add(l);
            return l;
        }

        FlatBtn Btn(Control p, string text, int x, int y, int w, Action click, bool primary = false, bool right = false)
        {
            var b = new FlatBtn(text, s, primary) { Location = new Point(x, y), Width = w };
            if (right) b.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            p.Controls.Add(b);
            return b;
        }

        static void OpenPath(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        static void ShowInFolder(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        static string Short(string path)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Paths.Under(path, home) ? "~" + Paths.Full(path).Substring(home.TrimEnd('\\').Length) : path;
        }

        string FolderLabel(string path) => Paths.Same(path, Paths.Downloads) ? "Downloads" : Short(path);

        // ------------------------------------------------------------ Home
        void BuildHome()
        {
            var p = NewPage("Home", "", out homeSub);
            power = new BigSwitch(s) { Location = new Point(0, S(72)), Width = p.Width, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            power.Changed += () =>
            {
                if (st.Paused(DateTime.UtcNow)) { st.PausedUntil = DateTime.MinValue; st.On = true; }
                else st.On = power.On;
                Save();
                RefreshStatus();
            };
            p.Controls.Add(power);
            todayLbl = Lbl(p, "", 0, S(150), p.Width - S(300), S(24), Theme.Text, fH2);
            sortFolderBtn = Btn(p, "Sort a folder…", p.Width - S(160), S(144), S(160), SortAFolder, false, true);
            resumeBtn = Btn(p, "Resume", p.Width - S(160) - S(120), S(144), S(110), Resume, true, true);
            cards = new FolderCards(s) { Location = new Point(0, S(180)), Width = p.Width, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            cards.Open += c => { if (Directory.Exists(c.Path)) OpenPath(c.Path); };
            p.Controls.Add(cards);
            recentLbl = Lbl(p, "Recent moves", 0, 0, p.Width - S(180), S(24), Theme.Text, fH2);
            recent = new MoveList(s) { Location = new Point(0, 0), Width = p.Width, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Empty = "New downloads you get from now on show up here." };
            recent.FolderName = k => st.Types.ContainsKey(k) ? st.Name(k) : "";
            recent.Act += OnMoveAct;
            recent.Menu += (it, pt) => { if (it.Tag is MoveRecord mr) MovesMenu(recent, mr); };
            p.Controls.Add(recent);
            homeViewBtn = ViewBtn(p, recent, "home", p.Width - S(166), 0);
            homeViewBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            p.Resize += (o, e) => LayoutHome();
            LayoutHome();
        }

        void LayoutHome()
        {
            if (cards == null) return;
            var p = cards.Parent;
            cards.Height = cards.NeededHeight(p.ClientSize.Width);
            recentLbl.Top = cards.Bottom + S(20);
            if (homeViewBtn != null) homeViewBtn.Top = recentLbl.Top - S(6);
            recent.Top = recentLbl.Bottom + S(8);
            recent.Height = Math.Max(S(60), p.ClientSize.Height - recent.Top);
        }

        // Minibar's Pause / Resume (Refill.exe --pause / --resume) changed settings.ini: take on the new pause
        // a rule added from the watcher's "Always" popup (or another window): shown on the Rules page straight away, and kept
        // here so this window's next save doesn't drop it
        bool TakeInRules(Settings f)
        {
            string Key(Settings x) => string.Join("\n", x.Rules.Select(r => r.Pack())) + "\n--\n" + string.Join("\n", x.NeverTouch);
            if (Key(f) == Key(st)) return false;
            st.Rules.Clear(); st.Rules.AddRange(f.Rules);
            st.NeverTouch.Clear(); st.NeverTouch.AddRange(f.NeverTouch);
            if (rulesList != null) RefreshRules();
            return true;
        }
        public bool TakeInRulesForTest(Settings f) => TakeInRules(f);

        void PickUpPause()
        {
            try
            {
                if (forTest) return;
                var f = Settings.Load();
                // what the Quick Download window and the watcher save themselves: taken in here too, so the next save from
                // this window doesn't put the old values back (the pin, the remembered folder, recent folders, the pairing code)
                st.DlQuickPin = f.DlQuickPin; st.DlQuickFolder = f.DlQuickFolder; st.DlRecent = f.DlRecent; st.DlQuick = f.DlQuick;
                if (f.DlToken.Length > 0) st.DlToken = f.DlToken;
                TakeInRules(f);
                if (f.Tray != st.Tray) { st.Tray = f.Tray; if (trayT != null && !trayT.IsDisposed) trayT.On = f.Tray; }   // "Hide this icon" in the tray menu
                if (f.PausedUntil == st.PausedUntil && f.On == st.On) return;
                st.PausedUntil = f.PausedUntil;
                st.On = f.On;
                RefreshStatus();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void Resume()
        {
            st.PausedUntil = DateTime.MinValue;
            st.On = true;
            Save();
            RefreshStatus();
        }

        void RefreshStatus()
        {
            var now = DateTime.UtcNow;
            bool paused = st.Paused(now);
            power.On = st.On && !paused;
            var watched = st.WatchedFolders().ToList();
            string where = watched.Count == 0 ? "no folders" : (Paths.Same(watched[0], Paths.Downloads) ? "Downloads" : Path.GetFileName(Paths.Full(watched[0]))) + (watched.Count > 1 ? " and " + (watched.Count - 1) + " more" : "");
            if (paused)
            {
                power.Title = "Paused";
                power.Sub = st.PausedUntil == DateTime.MaxValue ? "Until you resume" : "Until " + st.PausedUntil.ToLocalTime().ToString("HH:mm");
            }
            else if (st.On)
            {
                power.Title = "Refill is on";
                power.Sub = "Watching " + where + "  ·  sorts " + WaitText(st.WaitMinutes) + " after a download";
            }
            else
            {
                power.Title = "Refill is off";
                power.Sub = "New downloads stay put. Sort a folder when you want.";
            }
            resumeBtn.Visible = paused;
            if (autoT != null) autoT.On = st.On;
            power.Invalidate();
            homeSub.Text = SetUp ? "Sorting into " + Short(st.FilesRoot) : "";
            if (pauseLbl != null)
                pauseLbl.Text = !paused ? (st.On ? "Not paused." : "Refill is switched off on Home.") :
                    st.PausedUntil == DateTime.MaxValue ? "Paused until you resume." : "Paused until " + st.PausedUntil.ToLocalTime().ToString("HH:mm") + ".";
        }

        static string WaitText(double min) =>
            min < 1 ? (int)Math.Round(min * 60) + " seconds" : min == 1 ? "1 minute" : min.ToString("0.#") + " minutes";

        void RefreshCards()
        {
            var list = new List<FolderCards.Card>();
            int Count(Kind k)
            {
                string dir = SetUp ? st.TargetDir(k) : "";
                try { if (Directory.Exists(dir)) return k == Kind.Folders ? Directory.EnumerateDirectories(dir).Count() : Directory.EnumerateFiles(dir).Count(); } catch { }
                return -1;
            }
            foreach (var k in Kinds.All)
            {
                if (k == Kind.Logos || k == Kind.PFPs) continue;   // counted in the Images card
                int n = Count(k);
                if (k == Kind.Images)
                    foreach (var sub in new[] { Kind.Logos, Kind.PFPs })
                        if (!Paths.Same(st.TargetDir(sub), st.TargetDir(Kind.Images))) { int m = Count(sub); if (m >= 0) n = Math.Max(n, 0) + m; }
                if (n < 0) continue;   // not made yet: no card
                list.Add(new FolderCards.Card { Kind = k, Name = st.Name(k), Path = SetUp ? st.TargetDir(k) : "", Count = n, On = st.Types[k].On });
            }
            foreach (var c in st.Custom)
            {
                string dir = SetUp ? st.CustomDir(c) : "";
                int n = -1;
                try { if (Directory.Exists(dir)) n = Directory.EnumerateFiles(dir).Count(); } catch { }
                if (n < 0) continue;
                list.Add(new FolderCards.Card { Kind = Kind.Custom, Name = c.Name, Path = dir, Count = n, On = c.On });
            }
            cards.SetCards(list);
            LayoutHome();
        }

        // ------------------------------------------------------------ History
        void BuildHistory()
        {
            var p = NewPage("History", "", out histSub);
            undoTodayBtn = Btn(p, "Undo today", p.Width - S(124) - S(12), S(6), S(124), UndoToday, false, true);
            search = new DarkBox(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            search.Box.HandleCreated += (o, e) => Ux.Cue(search.Box, "Search by name, folder, reason or website");
            search.Box.TextChanged += (o, e) => RefreshMoves(true);
            search.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape && search.Box.Text.Length > 0) { search.Box.Text = ""; e.SuppressKeyPress = true; } };
            p.Controls.Add(search);
            list = new MoveList(s) { Location = new Point(0, S(122)), Size = new Size(p.Width, p.Height - S(122)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            list.FolderName = k => st.Types.ContainsKey(k) ? st.Name(k) : "";
            list.Act += OnMoveAct;
            list.Menu += (it, pt) => { if (it.Tag is MoveRecord mr) MovesMenu(list, mr); };
            p.Controls.Add(list);
            ViewBtn(p, list, "history", p.Width - S(124) - S(12) - S(8) - S(166), S(6));
        }

        void RefreshMoves(bool force)
        {
            int v = hist.Version;
            if (!force && v == seenVersion) return;
            seenVersion = v;
            var all = hist.All.Reverse().ToList();
            string q = search?.Box.Text.Trim() ?? "";
            var shown = q.Length == 0 ? all : all.Where(m =>
                (m.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (m.Reason ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (m.Site ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                Path.GetFileName(Path.GetDirectoryName(m.To ?? "") ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            list.SetRows(shown);
            list.Empty = q.Length == 0 ? "Nothing sorted yet." : "Nothing matches \"" + q + "\".";
            int done = all.Count(m => m.State == MoveState.Done);
            histSub.Text = all.Count == 0 ? "Every move Refill makes shows up here, with Undo." :
                done + (done == 1 ? " file" : " files") + " sorted  ·  drag a file out to copy it into Discord or a folder";
            recent.SetRows(all.Where(m => m.State != MoveState.Failed).Take(20));
            var today = DateTime.Now.Date;
            int n = all.Count(m => m.State == MoveState.Done && m.When.ToLocalTime().Date == today);
            todayLbl.Text = n == 0 ? "Nothing sorted today yet" : n == 1 ? "1 file sorted today" : n + " files sorted today";
            undoTodayBtn.Enabled = n > 0 && !busy;
            if (page == 0) RefreshCards();
        }

        void OnMoveAct(MoveRecord m, string act)
        {
            string where = m.State == MoveState.Undone ? m.RestoredTo : m.To;
            if (act == "open") { if (Paths.Exists(where)) OpenPath(where); return; }
            if (act == "show") { if (Paths.Exists(where)) ShowInFolder(where); return; }
            if (act == "undo") Work(() => engine.Undo(m.Id), err => { if (err != null) DarkDialog.Tell(this, "Couldn't undo", err, s); });
            if (act == "move") MoveMenu(m);
            if (act == "rename") RenameMove(m);
        }

        // "Move to…": fix a wrong guess, then offer "always do this"
        void MoveMenu(MoveRecord m)
        {
            if (Directory.Exists(m.To)) return;   // a whole folder only lives in Folders
            var menu = Menus.Make(s);
            menu.Head("Move " + m.Name + " to", s);
            foreach (var k in Kinds.All)
            {
                if (k == m.Kind || k == Kind.Folders || !st.Types[k].On || Paths.Same(st.TargetDir(k), Path.GetDirectoryName(m.To))) continue;
                var kind = k;
                menu.Item(st.Name(k), () => MoveTo(m, kind), s);
            }
            foreach (var c in st.Custom.Where(c => c.On && !Paths.Same(st.CustomDir(c), Path.GetDirectoryName(m.To))))
            {
                var name = c.Name;
                menu.Item(c.Name, () => MoveTo(m, Kind.Custom, name), s);
            }
            menu.Pop();
        }

        void MoveTo(MoveRecord m, Kind kind, string custom = null)
        {
            MoveRecord moved = null;
            Work(() => { moved = engine.MoveTo(m, kind, custom); return moved != null && moved.State == MoveState.Done ? null : "Refill couldn't move it" + (moved?.Error != null ? ": " + moved.Error : "."); }, err =>
            {
                if (err != null) { DarkDialog.Tell(this, "Couldn't move it", err, s); return; }
                var rule = Engine.SuggestRule(m, kind, custom);
                if (st.Rules.Any(r => r.BySite == rule.BySite && string.Equals(r.Pattern, rule.Pattern, StringComparison.OrdinalIgnoreCase))) return;
                string to = st.FolderName(kind, custom);
                using (var d = new DarkConfirm("Always do this?", "Moved to " + to + ". Send files " + rule.Describe() + " there from now on?\n\nYou can change the pattern next, and remove the rule any time on the Rules page.", "Always", s, "Just this once"))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!rule.BySite)
                    using (var d = new DarkInput("Files named like…", "* means anything, ? one letter. The rule sends matching files to " + to + ".", rule.Pattern, "Add rule", s))
                    {
                        if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                        rule.Pattern = d.Value.Replace("\\", "");
                    }
                st.Rules.Add(rule);
                Save();
                RebuildFolders();
            });
        }

        void UndoToday()
        {
            var today = DateTime.Now.Date;
            int n = hist.All.Count(m => m.State == MoveState.Done && m.When.ToLocalTime().Date == today);
            if (n == 0) return;
            using (var d = new DarkConfirm("Undo today?", "Puts the " + (n == 1 ? "file" : n + " files") + " Refill sorted today back where they came from. Refill won't move them again by itself.", "Undo " + n, s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            Work(() => { engine.UndoToday(out var errs); return errs.Count == 0 ? null : string.Join("\n", errs.Distinct().Take(5)); },
                 err => { if (err != null) DarkDialog.Tell(this, "Some files couldn't go back", err, s); });
        }

        // file work off the UI thread (a copy to another drive can take a while)
        void Work(Func<string> job, Action<string> done)
        {
            if (busy) return;
            busy = true;
            UseWaitCursor = true;
            Task.Run(() => { try { return job(); } catch (Exception ex) { Log.Crash(ex); return ex.Message; } })
                .ContinueWith(t =>
                {
                    busy = false;
                    UseWaitCursor = false;
                    RefreshMoves(true);
                    RefreshCards();
                    try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero); } catch { }
                    done(t.Result);
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ------------------------------------------------------------ Folders
        void BuildFolders()
        {
            foldersPage = NewPage("Folders", "Where sorted files go, which folders Refill looks in, and the types it sorts.", out _);
            Slim(foldersPage);
            Ux.Dark(foldersPage);
            RebuildFolders();
        }

        void RebuildFolders()
        {
            var p = foldersPage;
            var keep = p.AutoScrollPosition;
            p.SuspendLayout();
            foreach (var c in p.Controls.Cast<Control>().Skip(2).ToList()) { p.Controls.Remove(c); c.Dispose(); }
            p.AutoScrollPosition = Point.Empty;
            int w = p.ClientSize.Width - S(14), y = S(72);

            // 1. where sorted files go
            Lbl(p, "Your files folder", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Refill sorts into folders inside this one (Images, Videos, ...).", 0, y + S(26), w, S(22), Theme.Dim, fSmall);
            y += S(52);
            Lbl(p, SetUp ? Short(st.FilesRoot) : "Not picked yet", S(8), y, w - S(250), S(32), Theme.Text, fBody).TextAlign = ContentAlignment.MiddleLeft;
            Btn(p, "Change…", w - S(230), y, S(110), PickFilesRoot, false, true);
            Btn(p, "Open", w - S(110), y, S(110), () => { if (Directory.Exists(st.FilesRoot)) OpenPath(st.FilesRoot); }, false, true);
            y += S(64);

            // 2. where new files come from
            Lbl(p, "Folders Refill watches", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "New files and folders that land here get sorted. What was already there stays, unless you press Sort now (one Undo in History puts it all back).", 0, y + S(26), w, S(44), Theme.Dim, fSmall);
            y += S(74);
            var dlT = new Toggle("Downloads", s) { Location = new Point(0, y + S(2)), Width = w - S(130), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            dlT.On = st.WatchDownloads;
            dlT.Changed += () =>
            {
                st.WatchDownloads = dlT.On;
                if (dlT.On && !engine.Snap.Has(Paths.Downloads)) engine.Snap.Take(Paths.Downloads);
                Save(); RefreshStatus();
            };
            p.Controls.Add(dlT);
            Btn(p, "Sort now", w - S(120), y, S(120), () => SortNow(Paths.Downloads), false, true);
            y += S(42);
            foreach (var f in st.Watch.ToList())
            {
                var folder = f;
                Lbl(p, Short(folder), S(8), y, w - S(260), S(32), Theme.Text, fBody).TextAlign = ContentAlignment.MiddleLeft;
                Btn(p, "Sort now", w - S(250), y, S(120), () => SortNow(folder), false, true);
                Btn(p, "Stop watching", w - S(120), y, S(120), () => { st.Watch.RemoveAll(x => Paths.Same(x, folder)); Save(); RebuildFolders(); RefreshStatus(); }, false, true);
                y += S(42);
            }
            Btn(p, "Watch another folder…", 0, y + S(4), S(210), AddWatched);
            Btn(p, "Sort a folder…", S(220), y + S(4), S(160), SortAFolder);
            Lbl(p, "once, any folder", S(390), y + S(4), w - S(390), S(32), Theme.Dim, fSmall).TextAlign = ContentAlignment.MiddleLeft;
            y += S(66);

            // 3. what goes where
            Lbl(p, "Types", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Each type has a folder inside your files folder. Switch one off to leave those files alone, or type another folder name (Images\\PFPs works too).", 0, y + S(26), w, S(44), Theme.Dim, fSmall);
            y += S(74);
            foreach (var k in Kinds.All)
            {
                var kind = k;
                var t = new Toggle(Kinds.Label(k), s) { Location = new Point(0, y + S(4)), Width = S(200), Anchor = AnchorStyles.Top | AnchorStyles.Left };
                t.On = st.Types[k].On;
                t.Changed += () => { st.Types[kind].On = t.On; Save(); RefreshCards(); };
                p.Controls.Add(t);
                var box = new DarkBox(s) { Location = new Point(S(210), y), Size = new Size(Math.Max(S(200), w - S(210)), S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                box.Box.Text = st.Types[k].Folder;
                void Apply()
                {
                    string v = box.Box.Text.Trim().TrimEnd('\\', '/');
                    bool ok = v.Length > 0 && (Path.IsPathRooted(v) || v.Split('\\', '/').All(x => x.Length > 0 && x != ".." && x.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)) && v.IndexOfAny(Path.GetInvalidPathChars()) < 0;   // Images\PFPs is fine
                    if (!ok) { box.Box.Text = st.Types[kind].Folder; return; }
                    if (v == st.Types[kind].Folder) return;
                    st.Types[kind].Folder = v;
                    Save();
                    RefreshCards();
                    recent.Invalidate(); list.Invalidate();
                }
                box.Box.Leave += (o, e) => Apply();
                box.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Apply(); } };
                p.Controls.Add(box);
                y += S(44);
            }

            // his own types (they beat the built-in endings)
            foreach (var c in st.Custom.ToList())
            {
                var ct = c;
                var t = new Toggle(ct.Name, s) { Location = new Point(0, y + S(4)), Width = S(200), Anchor = AnchorStyles.Top | AnchorStyles.Left, Hint = null };
                t.On = ct.On;
                t.Changed += () => { ct.On = t.On; Save(); RefreshCards(); };
                p.Controls.Add(t);
                var l = Lbl(p, string.Join(" ", ct.Exts) + "  →  " + ct.Folder, S(210), y, w - S(210) - S(220), S(36), Theme.Sub, fBody);
                l.TextAlign = ContentAlignment.MiddleLeft;
                Btn(p, "Change…", w - S(210), y + S(2), S(100), () => EditCustom(ct), false, true);
                Btn(p, "Remove", w - S(100), y + S(2), S(100), () =>
                {
                    using (var d = new DarkConfirm("Remove " + ct.Name + "?", "Files ending in " + string.Join(" ", ct.Exts) + " go back to Refill's usual rules. The " + ct.Folder + " folder and what's in it stay.", "Remove", s))
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                    st.Custom.Remove(ct); Save(); RebuildFolders(); RefreshCards();
                }, false, true);
                y += S(44);
            }
            Btn(p, "+ Type", 0, y + S(4), S(110), AddTypeMenu);
            Lbl(p, "Your own type: a name, file endings and a folder. It beats Refill's own guess.", S(122), y + S(4), w - S(122), S(32), Theme.Dim, fSmall).TextAlign = ContentAlignment.MiddleLeft;
            y += S(64);
            Lbl(p, "Never touch and rules are on the Rules page.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(30);
            Lbl(p, "", 0, y + S(8), w, S(16));   // bottom margin when scrolled
            HookDrop(p);
            p.ResumeLayout();
            try { p.AutoScrollPosition = new Point(-keep.X, -keep.Y); } catch { }
        }

        // ------------------------------------------------------------ drop files on the window to sort them
        void HookDrop(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter -= OnDragEnter; c.DragEnter += OnDragEnter;
            c.DragDrop -= OnDragDrop; c.DragDrop += OnDragDrop;
            foreach (Control k in c.Controls) HookDrop(k);
        }

        void OnDragEnter(object o, DragEventArgs e)
        {
            if (SetUp && page == PDownloads && DroppedLinks(e.Data).Count > 0) { e.Effect = DragDropEffects.Copy; return; }
            if (SetUp && !e.Data.GetDataPresent(DataFormats.FileDrop) && DroppedLinks(e.Data).Count > 0) { e.Effect = DragDropEffects.Copy; return; }   // a link dragged from a browser onto any page
            bool ok = SetUp && !busy && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
        }

        void OnDragDrop(object o, DragEventArgs e)
        {
            if (page == PDownloads) { var links = DroppedLinks(e.Data); if (links.Count > 0) { BeginInvoke((Action)(() => AddLinks(links))); return; } }
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // a link dropped on any other page: it's a download, so show the Downloads page and add it there
                var links = DroppedLinks(e.Data);
                if (links.Count > 0) { BeginInvoke((Action)(() => { ShowPage(PDownloads); AddLinks(links); })); return; }
            }
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] dropped)) return;
            var files = dropped.Where(Paths.Exists).ToList();
            if (files.Count == 0) return;
            var leftList = new List<string>(); int moved = 0;
            BeginInvoke((Action)(() => Work(() =>
            {
                string batch = files.Count > 1 ? "drop-" + History.NewId() : "";
                foreach (var f in files)
                {
                    var d = engine.Evaluate(f, Mode.Explicit);
                    if (d.Verdict == Verdict.Move) { var r = engine.Sort(f, d, batch); if (r != null && r.State == MoveState.Done) { moved++; continue; } }
                    leftList.Add(Path.GetFileName(f) + ": " + (d.Verdict == Verdict.Move ? "couldn't move it" : d.Why));
                }
                return null;
            }, _ =>
            {
                if (leftList.Count == 0) return;   // all sorted: History and Home show them
                DarkDialog.Tell(this, (moved > 0 ? "Sorted " + moved + ", left " : "Left ") + leftList.Count,
                    string.Join("\n", leftList.Take(4)) + (leftList.Count > 4 ? "\n…and " + (leftList.Count - 4) + " more" : ""), s);
            })));
        }

        bool Allowed(string folder, out string why)
        {
            why = null;
            // a folder that only *contains* Pour's folder is fine: Pour's folder is a subfolder, and the engine leaves it alone anyway
            foreach (var pr in engine.Protected) if (Paths.Under(folder, pr)) { why = "Refill never touches " + Short(pr) + "."; return false; }
            if (SetUp && Paths.Under(folder, st.FilesRoot)) { why = "That's inside your files folder."; return false; }
            if (Path.GetPathRoot(Paths.Full(folder))?.TrimEnd('\\') == Paths.Full(folder)) { why = "Pick a folder, not a whole drive."; return false; }
            return true;
        }

        void AddWatched()
        {
            string f = FolderPicker.Pick(this, "Watch a folder", Paths.Downloads);
            if (f == null) return;
            if (!Allowed(f, out string why)) { DarkDialog.Tell(this, "Can't watch that folder", why, s); return; }
            if (st.WatchedFolders().Any(x => Paths.Same(x, f))) return;
            engine.Snap.Take(f);     // what's there now stays where it is
            st.Watch.Add(f);
            Save(); RebuildFolders(); RefreshStatus();
        }

        void AddNeverFile()
        {
            using (var d = new OpenFileDialog { Title = "A file Refill should never touch", InitialDirectory = Paths.Downloads, CheckFileExists = true })
                if (d.ShowDialog(this) == DialogResult.OK && !st.NeverTouch.Contains(d.FileName)) { st.NeverTouch.Add(d.FileName); Save(); RefreshRules(); }
        }

        void AddNeverFolder()
        {
            string f = FolderPicker.Pick(this, "A folder Refill should never touch", Paths.Downloads);
            if (f != null && !st.NeverTouch.Contains(f)) { st.NeverTouch.Add(f); Save(); RefreshRules(); }
        }

        void AddNeverPattern()
        {
            using (var d = new DarkInput("Never touch files named like…", "For example *invoice* or Screenshot*.png. * means anything, ? one letter. Letter case doesn't matter.", "", "Add", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                string v = d.Value.Replace("\\", "");
                if (!st.NeverTouch.Contains(v)) { st.NeverTouch.Add(v); Save(); RefreshRules(); }
            }
        }

        void SortNow(string folder)
        {
            if (!SetUp || busy) return;
            if (!Directory.Exists(folder)) { DarkDialog.Tell(this, "Folder not found", folder, s); return; }
            string name = FolderLabel(folder);
            using (var d = new DarkConfirm("Sort " + name + " now?", "Moves the files in " + name + " into your type folders, the way Refill would sort a new download. Programs it shouldn't move stay. One Undo in History puts them all back.", "Sort now", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            int moved = 0, waiting = 0; string batch = null;
            Work(() => { batch = engine.SortFolderNow(folder, out var m, out waiting); moved = m.Count; return null; }, _ =>
            {
                string text = moved == 0 ? "Nothing there to sort." : (moved == 1 ? "1 file" : moved + " files") + " sorted. History has an Undo for this.";
                if (waiting > 0) text += "\n\n" + waiting + (waiting == 1 ? " file is" : " files are") + " still downloading or open, so " + (waiting == 1 ? "it was" : "they were") + " skipped.";
                if (moved > 0 && batch != null)
                {
                    using (var d = new DarkConfirm("Sorted " + name, text, "OK", s, "Undo all"))
                        if (d.ShowDialog(this) == DialogResult.Cancel)
                            Work(() => { engine.UndoBatch(batch, out var errs); return errs.Count == 0 ? null : string.Join("\n", errs.Distinct().Take(5)); },
                                 err => { if (err != null) DarkDialog.Tell(this, "Some files couldn't go back", err, s); });
                }
                else DarkDialog.Tell(this, "Sorted " + name, text, s);
            });
        }

        // pick any folder and sort what's in it once (one Undo puts it back); works with automatic sorting off too
        void SortAFolder()
        {
            if (!SetUp || busy) return;
            string f = FolderPicker.Pick(this, "Sort a folder", Paths.Downloads);
            if (f == null) return;
            if (!Allowed(f, out string why)) { DarkDialog.Tell(this, "Can't sort that folder", why, s); return; }
            SortNow(f);
        }

        void PickFilesRoot()
        {
            string f = FolderPicker.Pick(this, "Pick your files folder", SetUp ? st.FilesRoot : SuggestedRoot());
            if (f == null) return;
            if (!Allowed(f, out string why) && !(SetUp && Paths.Same(f, st.FilesRoot))) { DarkDialog.Tell(this, "Can't use that folder", why, s); return; }
            UseFilesRoot(f);
        }

        // ------------------------------------------------------------ Settings
        void BuildSettings()
        {
            var p = NewPage("Settings", "Everything here takes effect right away.", out _);
            Slim(p);
            Ux.Dark(p);
            int y = S(72), w = p.Width - S(14);
            settingsCards.Clear();
            Card(y);

            autoT = new Toggle("Sort new downloads by itself", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "Off: Refill only sorts when you ask, with Sort a folder… or Sort now." };
            autoT.On = st.On;
            autoT.Changed += () => { st.On = autoT.On; if (st.On) st.PausedUntil = DateTime.MinValue; Save(); RefreshStatus(); };
            p.Controls.Add(autoT);
            y += S(58);

            startT = new Toggle("Start with Windows", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "Starts Refill's hidden watcher at sign-in, so downloads get sorted with this window closed." };
            startT.On = st.StartWithWindows;
            startT.Changed += () => { st.StartWithWindows = startT.On; Save(); Watcher.SyncStartup(st.StartWithWindows); };
            p.Controls.Add(startT);
            y += S(58);
            trayT = new Toggle("Show Refill in the tray", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "An icon by the clock to open Refill, pause or exit. Closing this window keeps it there." };
            trayT.On = st.Tray;
            trayT.Changed += () => { st.Tray = trayT.On; Save(); if (st.Tray) Watcher.EnsureRunning(); };
            p.Controls.Add(trayT);
            y += S(58);
            popT = new Toggle("Show a popup after each move", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "\"Moved X to Logos\" with Undo. It never takes focus and waits while a game is fullscreen." };
            popT.On = st.Popups;
            popT.Changed += () => { st.Popups = popT.On; Save(); undoPick.Enabled = st.Popups; };
            p.Controls.Add(popT);
            y += S(58);
            var undoL = Lbl(p, "Undo popup stays for", 0, y, FieldX, S(36), Theme.Text, fBody, false);
            undoL.TextAlign = ContentAlignment.MiddleLeft;
            undoPick = new Segmented(s, "1s", "2s", "3s", "4s", "5s") { Location = new Point(FieldX, y) };
            undoPick.Size = new Size(S(58) * 5 + S(8), S(36));
            undoPick.Index = Math.Max(0, Math.Min(4, st.UndoSeconds - 1));
            undoPick.Enabled = st.Popups;
            undoPick.Picked += i => { st.UndoSeconds = i + 1; Save(); };
            navTip.SetToolTip(undoPick, "How long the Undo popup waits in the corner. A ring on it counts down.");
            p.Controls.Add(undoPick);
            undoPick.BringToFront();
            y += S(56);

            Card(y);
            Lbl(p, "Wait after a download finishes", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Refill waits until a file has stopped changing for this long before it moves it.", 0, y + S(26), w, S(22), Theme.Dim, fSmall);
            y += S(54);
            double[] steps = { 0.5, 1, 2, 3, 5, 10, 15, 30 };
            Btn(p, "\u2212", 0, y, S(40), () => StepWait(steps, -1));
            waitVal = Lbl(p, WaitText(st.WaitMinutes), StepGap, y, S(120), S(32), Theme.Text, fBody, false);
            waitVal.TextAlign = ContentAlignment.MiddleCenter;
            Btn(p, "+", StepGap + S(120) + S(4), y, S(40), () => StepWait(steps, +1));
            y += S(62);

            Card(y);
            Lbl(p, "Pause", 0, y, w, S(24), Theme.Text, fH2);
            pauseLbl = Lbl(p, "", 0, y + S(26), w, S(22), Theme.Dim, fSmall);
            y += S(54);
            Btn(p, "Pause 1 hour", 0, y, S(140), () => { st.PausedUntil = DateTime.UtcNow.AddHours(1); Save(); RefreshStatus(); });
            Btn(p, "Pause until I resume", S(150), y, S(190), () => { st.PausedUntil = DateTime.MaxValue; Save(); RefreshStatus(); });
            Btn(p, "Resume", S(350), y, S(110), Resume);
            y += S(62);

            Card(y);
            // 2.0.2: Fizz's theme picker, three live mini windows; Minibar's "apply themes to all" still lands here (TakeOutsideTheme)
            var thL = Lbl(p, "Theme", 0, y, w, S(24), Theme.Text, fH2);
            themeRow = thL;
            themePick = new ThemeCards(s) { Location = new Point(0, y + S(34)), Width = w, Height = S(120), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Mode = Theme.Mode };
            themePick.Picked += m => SetTheme(m);
            p.Controls.Add(themePick);
            themePick.BringToFront();
            y += S(34) + S(120) + S(18);

            // Echoa's colour row: the + circle opens Refill's own dark colour picker
            var accL = Lbl(p, "Accent colour", 0, y, FieldX, S(36), Theme.Text, fBody, false);
            accL.TextAlign = ContentAlignment.MiddleLeft;
            var sw = new SwatchRow(s) { Location = new Point(FieldX, y), Width = w - FieldX, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            Theme.TryHex(st.Accent, out var cur);
            sw.Value = st.Accent.Length == 0 ? Theme.DefaultAccent : cur;
            sw.Picked += c =>
            {
                var oldAccent = Theme.Accent;
                Theme.SetAccent(c);
                RethemeQuick(Theme.P, oldAccent);
                Icon = Theme.AppIcon;   // the taskbar icon follows the accent too
                st.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                Save();
                RefreshAll(this);
            };
            p.Controls.Add(sw);
            sw.BringToFront();
            y += S(52);

            var zoomL = Lbl(p, "Zoom", 0, y, FieldX, S(32), Theme.Text, fBody, false);
            zoomL.TextAlign = ContentAlignment.MiddleLeft;
            zoomRow = zoomL;
            Btn(p, "\u2212", FieldX, y, S(40), () => StepZoom(-1));
            zoomVal = Lbl(p, st.Zoom + "%", FieldX + StepGap, y, S(64), S(32), Theme.Text, fBody, false);
            zoomVal.TextAlign = ContentAlignment.MiddleCenter;
            zoomVal.Cursor = Cursors.Hand;
            zoomVal.Click += (o, e) => SetZoom(100);
            Btn(p, "+", FieldX + StepGap + S(64) + S(4), y, S(40), () => StepZoom(+1));
            y += S(56);

            smoothT = new Toggle("Smooth scrolling and animations", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "Lists glide when you scroll and the side menu slides. Off: everything jumps straight there. Nothing runs while Refill sits still either way." };
            smoothT.On = st.Smooth;
            smoothT.Changed += () => { st.Smooth = Ux.Smooth = smoothT.On; Save(false); };
            p.Controls.Add(smoothT);
            y += S(58);
            namesT = new Toggle("Show page names in the side menu", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "Off: the menu folds down to its icons and the pages get the room. The arrow beside the logo does the same." };
            namesT.On = !st.NavFold;
            namesT.Changed += () => FoldNav(!namesT.On);
            p.Controls.Add(namesT);
            y += S(58);
            extPlayerT = new Toggle("Open media in default player", s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Hint = "A click on a video or song in the Gallery opens it in the player Windows uses for it. Off: it plays inside Refill. Right-click > Play always uses Refill's player." };
            extPlayerT.On = st.ExtPlayer;
            extPlayerT.Changed += () => { st.ExtPlayer = extPlayerT.On; Save(false); };
            p.Controls.Add(extPlayerT);
            y += S(70);

            y = BuildDownloadSettings(p, y, w);
            y = BuildConvertSettings(p, y, w);

            Card(y);
            Lbl(p, "Refill's own files", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "settings.ini, history.log (every move, used by Undo) and crash.log are in %APPDATA%\\Refill. Refill never deletes your files; it only moves them.", 0, y + S(26), w, S(40), Theme.Dim, fSmall);
            y += S(74);
            Btn(p, "Open data folder", 0, y, S(160), () => { Directory.CreateDirectory(Paths.DataDir); OpenPath(Paths.DataDir); });

            Cardify(p, settingsCards);
            // room under the last card, so its foot (and its shadow of padding) is never cut off at the end of the page
            int foot = p.Controls.Cast<Control>().Max(c => c.Bottom) + S(16) + S(24);
            p.Controls.Add(new SPanel { Bounds = new Rectangle(0, foot, 1, 1), BackColor = Theme.Bg, Anchor = AnchorStyles.Top | AnchorStyles.Left, Enabled = false, TabStop = false });

            // a hint that wraps to more lines (narrow or zoomed window) makes its toggle or its label taller and moves what's below down,
            // so no sentence is ever cut off with "..."
            var baseTop = p.Controls.Cast<Control>().ToDictionary(c => c, c => c.Top);
            var toggles = new[] { autoT, startT, trayT, popT, smoothT, namesT, extPlayerT }.Concat(dlToggles).Concat(cvToggles).ToArray();
            var notes = p.Controls.OfType<Label>().Where(l => l.TextAlign == ContentAlignment.TopLeft && (l.Anchor & AnchorStyles.Right) != 0 && l.Top >= settingsCards.Min()).ToArray();
            var noteH = notes.ToDictionary(l => l, l => l.Height);
            var growers = toggles.Cast<Control>().Concat(notes).ToArray();
            // pickers keep inside the column: on a narrow or zoomed window their parts get narrower instead of running off the side
            var picks = p.Controls.OfType<Segmented>().ToDictionary(c => c, c => c.Width);
            // Settings showing one switch in one huge empty card (since 2.0.3, seen again Dec 17 at 125%): the rows were sized
            // from each switch's own width, and that width can be stale. Shown again after the window was minimised or
            // squeezed, the page lays out its rows only after it has run this, so every hint was measured at a sliver of a
            // width, wrapped one word per line, and the first switch came out thousands of pixels tall. It pushed every
            // other row out of sight and stretched its card with it, and nothing measured again once the widths caught up.
            // Now each row's width comes from the page (the page's width less the gap the row keeps on its right, which
            // the anchors keep), and a page too narrow to read is left alone.
            var gapR = growers.ToDictionary(c => c, c => p.Width - c.Right);
            int RowWidth(Control c) => (c.Anchor & AnchorStyles.Right) != 0 ? Math.Max(S(120), p.Width - c.Left - gapR[c]) : c.Width;
            bool stacking = false;
            Action restack = () =>
            {
                if (stacking || p.IsDisposed || p.Width < S(320)) return;
                stacking = true;
                // 2.0.3: every row moves in one pass. Before, each move let the page redo its scroll range at once, so on
                // Windows the page could scroll half way through (rows placed for two different scroll positions: cards
                // on top of each other, and old pixels copied around, which showed as smeared or repeated text)
                p.SuspendLayout();
                try
                {
                    int scroll = p.AutoScrollPosition.Y;
                    int room = PageRoom(p) - S(18);
                    foreach (var kv in picks) kv.Key.Width = Math.Max(Math.Min(kv.Value, room - kv.Key.Left), kv.Key.Items.Length * S(52) + S(8));
                    var extra = growers.Select(c => c is Toggle t ? Math.Max(0, t.NeededHeight(RowWidth(t)) - S(50)) : Math.Max(0, NoteHeight((Label)c, RowWidth(c)) - noteH[(Label)c])).ToArray();
                    foreach (var kv in baseTop)
                    {
                        int add = 0;
                        for (int i = 0; i < growers.Length; i++) if (kv.Value > baseTop[growers[i]]) add += extra[i];
                        int i0 = Array.IndexOf(growers, kv.Key);
                        if (i0 >= 0) kv.Key.Height = (kv.Key is Toggle ? S(50) : noteH[(Label)kv.Key]) + extra[i0];
                        if (i0 >= 0 && (kv.Key.Anchor & AnchorStyles.Right) != 0) kv.Key.Width = RowWidth(kv.Key);   // and the width it was measured at
                        kv.Key.Top = kv.Value + add + scroll;
                    }
                }
                finally { p.ResumeLayout(true); stacking = false; }
                p.Invalidate(true);
            };
            p.Resize += (o, e) => restack();
            // 2.0.3: lay the rows out again when the page comes into view (a layout done while hidden could leave a card empty),
            // and catch up on whether the browser extension has called in since
            p.VisibleChanged += (o, e) => { if (p.Visible && !p.IsDisposed) { ShowExtension(); restack(); } };
            restack();
            RefreshStatus();
        }

        // ------------------------------------------------------------ Settings cards: each group of rows on its own rounded card
        readonly List<int> settingsCards = new List<int>();
        void Card(int y) => settingsCards.Add(y);
        int SettingsMaxW => S(880);   // past this the rows only get longer, so wide windows keep a comfortable column
        // the Settings column: as wide as the page up to SettingsMaxW, and centred in the space beside the menu
        Rectangle SettingsColumn(Rectangle c)
        {
            int w = Math.Min(c.Width, SettingsMaxW);
            return new Rectangle(c.X + Math.Max(0, (c.Width - w) / 2), c.Y, w, c.Height);
        }
        public Rectangle SettingsColumnForTest => pagePanels[SettingsPage].Bounds;

        // moves the rows built at x = 0 inside their cards (padding all round, even gaps between cards) and paints the cards behind them
        void Cardify(Panel p, List<int> tops)
        {
            int padX = S(18), padY = S(16), gap = S(14);
            var marks = tops.Distinct().OrderBy(v => v).ToList();
            var groups = marks.Select(_ => new List<Control>()).ToList();
            foreach (Control c in p.Controls)
            {
                if (c.Top < marks[0]) continue;   // the page's title and line under it
                int k = marks.FindLastIndex(m => c.Top >= m);
                groups[k].Add(c);
            }
            int prevBottom = int.MinValue;
            for (int k = 0; k < groups.Count; k++)
            {
                var g = groups[k];
                if (g.Count == 0) continue;
                int top = g.Min(c => c.Top), bottom = g.Max(c => c.Bottom);
                int newTop = prevBottom == int.MinValue ? top + padY : prevBottom + padY + gap + padY;
                int dy = newTop - top;
                foreach (var c in g)
                {
                    bool l = (c.Anchor & AnchorStyles.Left) != 0, r = (c.Anchor & AnchorStyles.Right) != 0;
                    if (l && r) { c.Left += padX; c.Width -= 2 * padX; }
                    else if (r) c.Left -= padX;
                    else c.Left += padX;
                    c.Top += dy;
                    OnCard(c);
                }
                prevBottom = bottom + dy;
            }
            var cards = groups.Where(g => g.Count > 0).ToList();
            // every card is as wide as the widest stretched row, so they line up as one column
            var stretched = cards.SelectMany(g => g).Where(c => (c.Anchor & (AnchorStyles.Left | AnchorStyles.Right)) == (AnchorStyles.Left | AnchorStyles.Right)).ToList();
            // the cards are the page's underlay (Theme.Underlay): the page paints them under its rows, and each row paints
            // the same cards behind itself, so a row's box never shows on its card and a glow can spill across it
            Theme.Underlay(p, (gr, clip) =>
            {
                var sm = gr.SmoothingMode;
                gr.SmoothingMode = SmoothingMode.AntiAlias;
                // one right edge for every card: the widest row of any of them (a stretched row, or a row of buttons on a
                // narrow window), never past the page
                int wide = Math.Min(PageRoom(p), cards.SelectMany(g => g).Where(c => c.Visible || stretched.Contains(c)).Select(c => c.Right).DefaultIfEmpty(0).Max() + padX);
                foreach (var g in cards)
                {
                    int top = g.Min(c => c.Top) - padY, bottom = g.Max(c => c.Bottom) + padY;
                    int right = wide;
                    var r = new Rectangle(0, top, right, bottom - top);
                    if (r.Bottom < clip.Top || r.Top > clip.Bottom) continue;
                    Theme.Tile(gr, r, Theme.Card, S(12), s);
                }
                gr.SmoothingMode = sm;
            });
        }

        // the width a page's rows can use: its client area, less the scroll bar where the client area still counts it (Mono)
        internal static int PageRoom(ScrollableControl p) => p.ClientSize.Width - (p.VerticalScroll.Visible && p.ClientSize.Width >= p.Width ? SystemInformation.VerticalScrollBarWidth : 0);

        // how tall a wrapped note needs to be at its width
        static int NoteHeight(Label l, int width = -1)
        {
            if (width < 0) width = l.Width;
            if (string.IsNullOrEmpty(l.Text) || width <= 0) return l.Height;
            var f = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
            return TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(1, width - l.Padding.Horizontal), int.MaxValue), f).Height + l.Padding.Vertical + 2;
        }

        // a control on a card takes the card's colour, and so do the controls inside it
        static void OnCard(Control c)
        {
            if (c.BackColor.ToArgb() == Theme.Bg.ToArgb()) c.BackColor = Theme.Card;
            foreach (Control k in c.Controls) OnCard(k);
        }

        void StepWait(double[] steps, int dir)
        {
            int i = Array.FindIndex(steps, v => v >= st.WaitMinutes - 0.001);
            if (i < 0) i = steps.Length - 1;
            if (dir > 0 && steps[i] <= st.WaitMinutes + 0.001) i++;
            else if (dir < 0) i--;
            i = Math.Max(0, Math.Min(steps.Length - 1, i));
            st.WaitMinutes = steps[i];
            waitVal.Text = WaitText(st.WaitMinutes);
            Save();
            RefreshStatus();
        }

        static void RefreshAll(Control c) { c.Invalidate(); foreach (Control k in c.Controls) RefreshAll(k); }

        // ------------------------------------------------------------ theme: Dark / OLED / Light (Settings > Theme), switched live
        ThemeCards themePick; Control themeRow;
        public ThemeCards ThemeCardsForTest => themePick;
        public Toggle TrayToggleForTest => trayT;
        public SwatchRow SwatchesForTest => pagePanels.Count == 0 ? null : pagePanels[SettingsPage].Controls.OfType<SwatchRow>().FirstOrDefault();
        public void ScrollToThemeForTest() { var p = pagePanels[SettingsPage]; p.AutoScrollPosition = new Point(0, themeRow.Top - p.AutoScrollPosition.Y - S(110)); }
        // one field column for every labelled row in Settings, so pickers, steppers and values all start at the same x
        int FieldX => S(200);
        // a stepper: the - button, a small gap, the value, the same gap, the + button (the value sits exactly in the middle)
        int StepGap => S(40) + S(4);

        // the Quick Download window opened from the Downloads page stays open (pinned) through a theme or accent change
        void RethemeQuick(Palette old, Color oldAccent)
        {
            try { if (quickOpen != null && !quickOpen.IsDisposed) quickOpen.Retheme(old, oldAccent); } catch (Exception ex) { Log.Crash(ex); }
        }

        public void SetTheme(ThemeMode m)
        {
            try
            {
                st.Theme = Theme.ModeName(m);
                Save();   // the watcher picks it up for its popups
                if (Theme.Mode == m) return;
                var oldP = Theme.P;
                Theme.SetMode(m);
                RethemeQuick(oldP, Theme.Accent);
                BackColor = Theme.Bg;
                if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
                Rebuild(Theme.Zoom, true);   // every page is built again with the new colours
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // Minibar's "Apply to all apps" wrote theme= and accent= into settings.ini and told every app: this window takes them
        // on at once (and keeps them, so its next save doesn't write the old ones back). True when anything changed.
        public bool TakeOutsideTheme(Settings f)
        {
            try
            {
                var m = Theme.ParseMode(f.Theme);
                string acc = f.Accent.Length > 0 && Theme.TryHex(f.Accent, out var ac) ? (ac.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(ac)) : "";
                bool modeChanged = m != Theme.Mode, accentChanged = !string.Equals(acc, st.Accent, StringComparison.OrdinalIgnoreCase);
                st.Theme = Theme.ModeName(m);
                st.Accent = acc;
                if (!modeChanged && !accentChanged) return false;
                var oldP = Theme.P; var oldAccent = Theme.Accent;
                Theme.SetAccent(acc.Length > 0 && Theme.TryHex(acc, out var c) ? c : Theme.DefaultAccent);
                Theme.SetMode(m);
                RethemeQuick(oldP, oldAccent);
                Icon = Theme.AppIcon;
                BackColor = Theme.Bg;
                if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
                Rebuild(Theme.Zoom, true);   // every page, the Theme picker and the colour swatches included
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }

        // ------------------------------------------------------------ first run: pick the files folder
        // only seen if Refill couldn't make its own folder on first start (Migrate.FirstRun)
        static string SuggestedRoot() => Paths.DefaultFilesRoot;

        void BuildSetup()
        {
            var c = Content;
            setup = new SPanel { Location = c.Location, Size = c.Size, BackColor = Theme.Bg, Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            int w = c.Width;
            setup.Controls.Add(new SLabel { Text = "Welcome to Refill", Font = fTitle, ForeColor = Theme.Text, AutoSize = true, Location = new Point(0, 0), BackColor = Theme.Bg });
            Lbl(setup, "Pick the folder your sorted files should live in.", 0, S(39), w, S(28), Theme.Sub, fSmall);
            Lbl(setup, "Refill sorts new downloads into folders inside it: Images (with Logos & Icons and PFPs inside), Videos, Audio, Installers, Archives, Documents and Other. " +
                       "Each folder is made only when its first file arrives. You can rename them or turn any off later.\n\n" +
                       "Files already in Downloads stay where they are. Programs and folders are never moved.",
                0, S(84), w, S(140), Theme.Text, fBody);
            Lbl(setup, "Suggested", 0, S(236), w, S(22), Theme.Sub, fSmall);
            var sug = Lbl(setup, SuggestedRoot(), 0, S(258), w, S(30), Theme.Text, fH2);
            Btn(setup, "Use this folder", 0, S(306), S(160), () => UseFilesRoot(sug.Text), true);
            Btn(setup, "Pick another…", S(170), S(306), S(150), PickFilesRoot);
            Controls.Add(setup);
        }

        void UseFilesRoot(string f)
        {
            try { Directory.CreateDirectory(f); }
            catch (Exception ex) { DarkDialog.Tell(this, "Can't use that folder", ex.Message, s); return; }
            bool first = !SetUp;
            st.FilesRoot = Paths.Full(f);
            if (first)
                foreach (var w in st.WatchedFolders())   // what's in Downloads right now stays where it is
                    try { if (!engine.Snap.Has(w)) engine.Snap.Take(w); } catch (Exception ex) { Log.Crash(ex); }
            Save();
            if (first && !forTest) { Watcher.SyncStartup(st.StartWithWindows); Watcher.EnsureRunning(); }
            RebuildFolders();
            RefreshStatus();
            ShowPage(first ? 0 : page);
        }

        // ------------------------------------------------------------ nav
        // the kit's rows: from 72 down in steps of 40, 34 high, 8 in from the edge folded and 12 open
        int NavPad => (int)Math.Round(S(8) + S(4) * NavOpen);
        Rectangle NavItem(int i) => new Rectangle(NavPad, S(72) + NavSlot(i) * S(40), NavW - 2 * NavPad, S(34));
        // 0 = folded, 1 = open; follows the width while it slides, so the header glyph and the wordmark move with it
        double NavOpen => Math.Max(0, Math.Min(1, (NavW - NavSlim) / (double)Math.Max(1, NavFull - NavSlim)));
        // the header: the Refill glyph on a hover pill. Folded it sits in the middle; open it slides left beside the
        // "Refill" wordmark. A click folds or opens the menu.
        Rectangle FoldBox
        {
            get
            {
                // the kit's logo row: 36 high at 14, the glyph square at 12 + 6 x open
                int w = S(36), x = (int)Math.Round(Ease.Lerp((NavW - w) / 2.0, S(12) + S(6) * NavOpen - S(4), NavOpen));
                return new Rectangle(x, S(14), w, w);
            }
        }
        public Rectangle FoldBoxForTest => FoldBox;
        public string NavTipForTest(int h) => TipFor(h);
        public double PillForTest => pillT == null ? page : pillT.Value;
        const int FoldIndex = 1000;
        readonly ToolTip navTip = NavTip();
        Tween navT, pillT;
        // each row's own feel, as in the kit: its hover fades in 140 and out 240 (so leaving one row fades it while the
        // next lights), a press springs the row in (1 - .045 x press) and a click bumps it (+.02 over 460 ms)
        readonly Dictionary<int, KitFeel> navFeel = new Dictionary<int, KitFeel>();
        KitFeel NavFeel(int i)
        {
            if (!navFeel.TryGetValue(i, out var f))
                navFeel[i] = f = new KitFeel(this, () => { if (!IsDisposed && IsHandleCreated) Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); });
            return f;
        }
        double NavHover(int i) => navFeel.TryGetValue(i, out var f) ? (Anim.Enabled ? f.Hover.Value : (i == hoverNav ? 1 : 0)) : 0;
        double NavGrow(int i) => navFeel.TryGetValue(i, out var f) ? 1 - .045 * f.Press.Value + .02 * f.BumpNow : 1;
        public double NavHoverForTest(int i) => NavHover(i);
        public double NavWidthForTest => NavW;
        public Rectangle NavItemForTest(int i) => NavItem(i);
        // 0 move, 1 press, 2 release, 3 leave
        public void NavMouseForTest(Point p, int what)
        {
            var e = new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0);
            if (what == 0) OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));
            else if (what == 1) OnMouseDown(e);
            else if (what == 2) OnMouseUp(e);
            else OnMouseLeave(EventArgs.Empty);
        }
        public double NavGrowForTest(int i) => NavGrow(i);
        int navFrom, navTo;

        static ToolTip NavTip()
        {
            var t = new ToolTip { OwnerDraw = true, InitialDelay = 250, ReshowDelay = 50, UseAnimation = false, UseFading = false };
            t.Popup += (o, e) =>
            {
                float k = TipScale(e.AssociatedControl);
                var z = TextRenderer.MeasureText(t.GetToolTip(e.AssociatedControl) ?? "", TipFont(k), Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                e.ToolTipSize = new Size(z.Width + (int)(20 * k), z.Height + (int)(12 * k));
            };
            t.Draw += (o, e) =>
            {
                e.Graphics.Clear(Theme.CardHi);
                using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                TextRenderer.DrawText(e.Graphics, e.ToolTipText, TipFont(TipScale(e.AssociatedControl)), e.Bounds, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            };
            return t;
        }

        // the side menu's tips at the scale of the screen the window is on (not the main screen's), and the zoom
        static float TipScale(Control c)
        {
            int d = 0;
            try { if (c != null && c.IsHandleCreated) d = Native.WindowDpi(c.Handle); } catch { }
            return (d > 0 ? d / 96f : 1f) * Theme.Zoom;
        }
        static readonly Dictionary<int, Font> tipFonts = new Dictionary<int, Font>();
        public static Font TipFont(float k)
        {
            int px = Math.Max(9, (int)Math.Round(12 * k));   // 9 pt is 12 pixels at 100%
            lock (tipFonts)
            {
                if (!tipFonts.TryGetValue(px, out var f)) tipFonts[px] = f = new Font(SystemFonts.StatusFont.FontFamily, px, GraphicsUnit.Pixel);
                return f;
            }
        }

        // folds or opens the side menu; it slides (180 ms, easing out) when animations are on, and the clock stops once it's there
        public void FoldNav(bool fold)
        {
            if (st.NavFold == fold && navAnim == null) return;
            int from = NavW;
            st.NavFold = fold;
            Save(false);
            if (namesT != null && namesT.On == fold) namesT.On = !fold;
            navTip.SetToolTip(this, "");
            if (!Anim.Enabled || !Visible || forTest) { navAnim = null; navT?.Snap(1); LayoutPages(); Invalidate(); return; }
            navFrom = from; navTo = fold ? NavSlim : NavFull;
            if (navT == null) navT = new Tween(1, NavStep);
            navT.Snap(0);
            navT.To(1, 180);   // the kit's sidebar fold: 180 ms at the Snappy pace (x .65), as its Anim.To("nav", .., 180)
        }

        void NavStep()
        {
            bool end = !navT.Running && navT.Value >= 1;
            navAnim = end ? (int?)null : (int)Math.Round(Ease.Lerp(navFrom, navTo, navT.Value));
            LayoutPages(end);
            Invalidate();
            Update();
        }

        void ShowPage(int i)
        {
            int was = page;
            page = i;
            if (pillT == null) pillT = new Tween(NavSlot(i), () => Invalidate(new Rectangle(0, 0, NavW, ClientSize.Height)));
            pillT.To(NavSlot(i), Kit.Slide);   // the kit's highlight glides 260 ms
            bool ready = SetUp;
            // big update: the old page goes away first, then the new one comes in. 2.0.3 could leave the Folders page's pixels
            // beside an empty Settings card: the switch did a lot of work (every history row rebuilt) before anything painted,
            // and the fade's snapshot of a scrolled page can come out without its rows
            for (int k = 0; k < pagePanels.Count; k++) if (k != i && pagePanels[k].Visible) pagePanels[k].Visible = false;
            setup.Visible = !ready;
            if (i >= 0 && i < pagePanels.Count && pagePanels[i].Visible != ready) pagePanels[i].Visible = ready;
            if (ready)
            {
                RefreshStatus();
                if (i == 0 || i == PHistory) RefreshMoves(true);   // only the pages that list moves rebuild them
                if (i == 0) RefreshCards();
                PageShown(i);
                pagePanels[i].PerformLayout();
            }
            if (ready && was != i && Anim.Enabled && Visible && (!forTest || FadeForTest) && pagePanels[i].AutoScrollPosition.Y == 0) PageFade.Over(this, pagePanels[i], s);
            Invalidate(true);   // the whole window and every row on the new page, so nothing from the old page stays on screen
            if (Visible && IsHandleCreated && !forTest) Update();
        }

        // tests: which pages (and page fades) are on screen
        public IEnumerable<Control> ShownPagesForTest => pagePanels.Where(p => p.Visible).Cast<Control>().Concat(Controls.OfType<PageFade>());

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Theme.Back(g, this);
            // DrinkUIKit's sidebar (Card nav): the Nav colour with a Border line at its right edge
            using (var b = new SolidBrush(Theme.Nav)) g.FillRectangle(b, 0, 0, NavW, ClientSize.Height);
            g.SmoothingMode = SmoothingMode.None;   // a crisp 1px line, not two half-tone rows
            using (var b = new SolidBrush(Theme.Border)) g.FillRectangle(b, NavW - Math.Max(1, S(1)), 0, Math.Max(1, S(1)), ClientSize.Height);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool narrow = NavNarrow;
            double open = NavOpen;
            var fb = FoldBox;
            // the logo row: the whole row lights with the accent at 14% on hover (radius 10)
            var row = new RectangleF(NavPad, S(14), NavW - 2 * NavPad, S(36));
            double lh = NavHover(FoldIndex);
            if (lh > 0) Kit.Fill(g, row, S(10), Kit.Alpha(Theme.Accent, .14 * lh));
            Theme.DrawGlyphLogo(g, new RectangleF(fb.X + (fb.Width - S(28)) / 2f, fb.Y + (fb.Height - S(28)) / 2f, S(28), S(28)), Theme.LogoInk);
            if (open > 0.08)
            {
                // the wordmark (16 px bold), cut at the menu's edge while it slides
                var tr = new Rectangle(fb.Right + S(6), fb.Y, Math.Max(0, NavW - fb.Right - S(12)), fb.Height);
                if (tr.Width > 0)
                    TextRenderer.DrawText(g, "Refill", fLogoText, tr, Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (SetUp)
            {
                // the chosen page: Inner with an Edge outline, radius 10, gliding between rows
                var r0 = NavItem(0);
                double pos = pillT == null ? NavSlot(page) : pillT.Value;
                var pill = new RectangleF(r0.X, (float)(r0.Y + pos * S(40)), r0.Width, r0.Height);
                NavPill(g, pill);
                for (int i = 0; i < pages.Length; i++)
                {
                    if (!NavShown(i)) continue;
                    var r = NavItem(i);
                    double h = NavHover(i);
                    var gs = KitFeel.ScaleAbout(g, r, NavGrow(i));
                    if (i != page && h > 0) Kit.Fill(g, r, S(10), Kit.Alpha(Theme.Accent, .12 * h));
                    Color nc = i == page ? Theme.Text : Kit.Mix(Theme.Sub, Theme.Text, h);
                    Color ic = i == page ? Theme.AccentText : nc;
                    // 16 px line icons, centred when folded and 10 in from the row's edge when open
                    int box = S(16);
                    var ib = new Rectangle((int)Math.Round(r.X + (r.Width - box) / 2.0 * (1 - open) + S(10) * open), r.Y + (r.Height - box) / 2, box, box);
                    if (Icons.Has(navGlyphs[i])) Icons.Draw(g, navGlyphs[i], ib, ic, box, 0.1f, 1.6f * s);
                    else Icons.Glyph(g, navGlyphs[i], fNavIcon, ib, ic);
                    if (open > 0.08) TextRenderer.DrawText(g, pages[i], fNav, new Rectangle(r.X + S(36), r.Y, Math.Max(0, r.Width - S(38)), r.Height), nc, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    g.Restore(gs);
                }
            }
            // the version, small and dim, centred at the bottom
            TextRenderer.DrawText(g, "v" + Application.ProductVersion, fVer, new Rectangle(0, ClientSize.Height - S(28), NavW, S(18)), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // the chosen page (the kit's Card nav): Inner, outlined in Edge
        void NavPill(Graphics g, RectangleF pill)
        {
            Kit.Fill(g, pill, S(10), Theme.Inner);
            Kit.Stroke(g, pill, S(10), Theme.KitEdge, Math.Max(1, s));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1;
            if (SetUp) for (int i = 0; i < pages.Length; i++) if (NavShown(i) && NavItem(i).Contains(e.Location)) h = i;
            if (h < 0 && FoldBox.Contains(e.Location)) h = FoldIndex;
            if (h != hoverNav)
            {
                if (hoverNav != -1) NavFeel(hoverNav).Leave();
                hoverNav = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                if (h != -1) NavFeel(h).Enter();
                Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
                // folded: the page's name shows beside its icon; the header says what a click does
                navTip.Hide(this);
                navTip.SetToolTip(this, TipFor(h));
            }
        }

        string TipFor(int h) => h == FoldIndex ? (st.NavFold ? "Expand sidebar" : "Collapse sidebar") : NavNarrow && h >= 0 && h < pages.Length ? pages[h] : "";

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hoverNav != -1) { NavFeel(hoverNav).Leave(); hoverNav = -1; Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); } }

        int navDown = -1;
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || hoverNav == -1) return;
            navDown = hoverNav;
            if (navDown != FoldIndex) NavFeel(navDown).Down();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int down = navDown; navDown = -1;
            if (down >= 0 && down != FoldIndex) NavFeel(down).Up();
            if (e.Button != MouseButtons.Left) return;
            if (FoldBox.Contains(e.Location)) { FoldNav(!st.NavFold); return; }
            if (SetUp) for (int i = 0; i < pages.Length; i++) if (NavShown(i) && NavItem(i).Contains(e.Location)) { NavFeel(i).Fire(); ShowPage(i); }
        }

        // for the offscreen layout check (tests --render)
        public void ShowPageForTest(int i) => ShowPage(i);
        public DragDropEffects DragEnterForTest(IDataObject d) { var e = new DragEventArgs(d, 0, 0, 0, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None); OnDragEnter(this, e); return e.Effect; }
        public List<string> DroppedLinksForTest(IDataObject d) => DroppedLinks(d);
        public void SearchForTest(string q) => search.Box.Text = q;
        public void ScrollFoldersForTest() { foldersPage.AutoScrollPosition = new Point(0, 2000); }
    }
}
