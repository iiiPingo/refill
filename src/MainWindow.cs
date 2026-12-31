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
        readonly string[] pages = { "Home", "Downloads", "Folders", "Gallery", "Stats", "Rules", "Clean up", "Left alone", "History", "Settings", "Convert", "osu!", "Everyday", "Setup" };
        readonly string[] navGlyphs = { Glyphs.Home, DlGlyph.Down, Glyphs.Folder, Glyphs.Gallery, Glyphs.Stats, Glyphs.Rules, Glyphs.Clean, Glyphs.Left, Glyphs.History, Glyphs.Settings, Glyphs.Convert, "\uE768", "\uF720", "\uE8FD" };
        readonly List<Panel> pagePanels = new List<Panel>();
        Font fBody, fWord, fSmall, fTitle, fNav, fH2, fNavIcon, fLogoText, fCode, fVer;
        readonly Timer timer;
        int page, hoverNav = -1, seenVersion = -1, ticks;
        bool busy;
        bool closeWhenDone;   // closed while files were moving
        PhoneWindow closeAfter;   // closed while this one was still sending to a phone

        // Home
        // History
        DarkBox search; MoveList list; Label histSub; FlatBtn undoTodayBtn, goneBtn, histClearBtn;
        // Folders
        Panel foldersPage;
        readonly Dictionary<Panel, OverlayScroll> bars = new Dictionary<Panel, OverlayScroll>();
        // a scrolling page gets a slim overlay bar at the window's edge in place of the white Windows one
        // (no anchors: they moved the page first and its bar's Place then moved it again, twice the layouts at every step
        // of a resize, with the native bar in view between the two)
        void Slim(Panel p) { p.Anchor = AnchorStyles.Top | AnchorStyles.Left; p.AutoScroll = true; var b = new OverlayScroll(p, s); bars[p] = b; b.Place(Content); }
        public Panel PageForTest(int page) => pagePanels[page];
        // 2.2.0: the Settings section that is showing (the old tests looked at the one long page)
        public Panel SettingsScrollForTest => SectionForTest(secKey);
        public Rectangle ContentForTest => ContentFor(ClientSize);
        public bool NamesToggleForTest => namesT != null && namesT.On;
        public OverlayScroll BarForTest(int page) => bars.TryGetValue(page == SettingsPage && SettingsScrollForTest != null ? SettingsScrollForTest : pagePanels[page], out var b) ? b : null;
        // Settings
        Label waitVal, pauseLbl; Toggle startT, trayT, autoT, smoothT, namesT, extPlayerT; Segmented textPick; Control zoomRow;
        public Segmented TextPickForTest => textPick;
        // which of the four text sizes a zoom is nearest to
        public static int TextSizeIndex(int zoom)
        {
            var z = Settings.TextSizes;
            int best = 0;
            for (int i = 1; i < z.Length; i++) if (Math.Abs(z[i] - zoom) < Math.Abs(z[best] - zoom)) best = i;
            return best;
        }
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
        int H => S(660) + CapH;
        Rectangle Content => ContentFor(new Size(W, H));
        Rectangle ContentFor(Size client) => new Rectangle(NavW + S(28), PageY, client.Width - NavW - S(52), client.Height - PageY - S(22));
        int PageY => LogoY + S(18) - (fTitle?.Height ?? S(26)) / 2 + S(1);   // the title's middle on the logo's
        bool HasRoot => !string.IsNullOrWhiteSpace(st.FilesRoot);
        bool SetUp => HasRoot && run == null;   // Setup is open (the first time, or again): the pages behind it rest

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
            if (!forTest) Shown += (o, e) => { try { TakeOsu(); } catch (Exception ex) { Log.Crash(ex); } };
            if (!forTest) Shown += (o, e) => { try { TakeTidy(); } catch (Exception ex) { Log.Crash(ex); } };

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
            }
            catch (Exception hid) { Log.Hidden(hid); }
            if (System.Threading.Interlocked.Exchange(ref linkedDirty, 0) == 1) BeginInvoke((Action)LinkedChanged);
        }

        // the newest files, all of them: the Gallery (not while Setup is up)
        public void ShowGallery() { if (run == null) ShowPage(PGallery); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_SHOW && m.Msg != 0)
            {
                closeWhenDone = false; closeAfter = null;   // closed while files were moving or being sent, and wanted again: it stays
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Show(); Activate();
                try { Native.SetForegroundWindow(Handle); } catch (Exception hid) { Log.Hidden(hid); }
                TakeConvertInbox();
                TakeDlFocus();
                TakeOsu();
                TakeTidy();
                LookUpdate(true);
                return;
            }
            if (m.Msg == Native.WM_GALLERY && m.Msg != 0) { ShowGallery(); return; }
            if (Native.WokeUp(m)) GlassUi.Afresh();
            if (m.Msg == 0x0219) DeviceChanged();   // WM_DEVICECHANGE: a drive came or went
            if (m.Msg == Native.WM_EXIT && m.Msg != 0) { exiting = true; Close(); return; }
            if (m.Msg == Native.WM_CHANGED && m.Msg != 0) { PickUpPause(); RefreshMoves(true); LookAtGroups(); LookUpdate(false); return; }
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
            if (CapMessage(ref m)) return;
            base.WndProc(ref m);
        }

        void BuildUi()
        {
            fBody = Theme.Body(10f);
            fWord = Theme.Word(10f);   // what a button's words are drawn in
            fSmall = Theme.Body(9f);
            fTitle = Theme.UiTitle(15f);
            fH2 = Theme.UiSemi(10.5f);
            fNav = Theme.Word(10.5f);
            fNavIcon = Theme.SymbolFont(11f);
            fLogoText = Theme.UiTitle(13f);
            fVer = Theme.Body(8.75f);   // the kit's 10.5 px version line
            fCode = Theme.UiSemi(10f);
            fStar?.Dispose(); fStar = Theme.UiSemi(8.5f);   // the names under Starred

            BuildHome();        // the order here is the sidebar's order
            BuildDownloads();
            BuildFolders();
            BuildGallery();
            BuildStats();
            pagePanels.Add(new Panel { Visible = false, Size = new Size(1, 1) });   // 5 was the Rules page: its number stays taken, and opening it opens the rules on Folders
            Controls.Add(pagePanels[PRules]);
            BuildCleanup();
            BuildLeft();
            BuildHistory();
            BuildSettings();
            BuildConvert();     // page 10, shown above Settings (NavSlot) only when the converter is on
            BuildOsu();       // page 11, above Settings only with osu mode on
            BuildEveryday();  // page 12, inside Manage
            BuildSetupPage(); // page 13, inside Manage
            BuildSetup();
            LayoutPages();
        }

        // pages are built at the design size (W × H) and then stretched to the real window, so their anchors work out
        // the pages follow the window (the slim scroll bars need their page's spot, so this does it rather than the anchors)
        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            // while an edge is dragged only the page in view is laid out; the others catch up when the drag ends
            if (pagePanels.Count > 0) try { LayoutPages(!sizing); } catch (Exception ex) { Log.Crash(ex); }
            // the flat look draws the page's gradient for the window's size, so every child takes the new one (the glass
            // draws the whole window itself)
            if (GlassUi.Of(this) == null) Invalidate(true);
        }

        bool sizing;
        protected override void OnResizeBegin(EventArgs e) { sizing = true; base.OnResizeBegin(e); }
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
            // (WinForms would add the height of Windows' own title bar, which this window hasn't got)
            if (IsHandleCreated && WindowState == FormWindowState.Normal) Size = SizeFromClientSize(new Size(x, y));
            else base.SetClientSizeCore(x, y);
            // and if Windows still gave a different size (a screen-size limit), take the real one from the window
            if (IsHandleCreated) try { UpdateBounds(); } catch (Exception ex) { Log.Crash(ex); }
        }

        void LayoutPages(bool all = true)
        {
            var c = ContentFor(ClientSize);
            foreach (var p in pagePanels)
            {
                if (!all && !p.Visible) continue;   // while the menu slides, only the page in view moves
                if (pagePanels.Count > SettingsPage && p == pagePanels[SettingsPage])
                {
                    // 2.2.0: the page runs to the window's edge (the slim bar is pinned there); its title, list and section sit in the centred column
                    setContentW = c.Width;
                    p.Bounds = new Rectangle(c.X, c.Y, Math.Max(c.Width, ClientSize.Width - c.X), c.Height);
                    if (setHost == p) LayoutSettings();   // the column may have changed without the page's own size changing
                }
                else if (bars.TryGetValue(p, out var bar)) bar.Place(c);
                else p.Bounds = c;
            }
            if (setup != null) setup.Bounds = Body;
        }

        // ------------------------------------------------------------ zoom (Ctrl + wheel, Ctrl + / Ctrl -, Ctrl + 0, Settings > Zoom)
        Size MinClient(float scale) => new Size((int)Math.Round(780 * scale), (int)Math.Round(562 * scale));   // 38 of it the strip at the top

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

        public int ZoomPercent => LookOf.Zoom;

        public void StepZoom(int dir)
        {
            var steps = Settings.ZoomSteps;
            int now = LookOf.Zoom, i = Array.IndexOf(steps, now);
            if (i < 0) i = Array.FindIndex(steps, v => v >= now);
            if (i < 0) i = steps.Length - 1;
            else if (dir > 0 && steps[i] > now) i--;   // between two steps: + goes to the next one up
            SetZoom(steps[Math.Max(0, Math.Min(steps.Length - 1, i + dir))]);
        }

        public void SetZoom(int pct)
        {
            KeepSize();   // a card size still being wheeled is saved as it is, not lost in the rebuild
            pct = Math.Min(Settings.ClampZoom(pct), MaxZoom());
            if (pct == LookOf.Zoom) return;
            LookOf.Zoom = pct;
            if (run != null) { Later(() => WearLook(Draft)); return; }   // Setup keeps it at Finish
            if (textPick != null) textPick.Index = TextSizeIndex(pct);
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

        void Behind(Action change) { if (forTest) change(); else LookCover.Behind(this, change); }

        void ApplyZoom()
        {
            zoomPending = false;
            float z = LookOf.Zoom / 100f * mon;
            if (Math.Abs(z - Theme.Zoom) < 0.001f) return;
            Behind(() => Rebuild(z, false));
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
                // built again, not gone back to its start: what was open, how far down it was, what was picked and typed
                var here = SetUp && pagePanels.Count > 0 ? Here() : null; float before = s;
                string find = dlSearch?.Box.Text ?? "", wants = dlBox?.Box.Text ?? "", asked = setSearch?.Box.Text ?? ""; int only = dlFilter?.Index ?? 0;
                var drive = KeepDrive();
                if (look != null) look.Request.Index = Math.Max(0, look.Request.Files.IndexOf(look.Current));
                if (run != null && setBody != null && !setBody.IsDisposed) run.Scroll = -setBody.AutoScrollPosition.Y / s;
                foreach (var b in bars.Values) { Controls.Remove(b); b.Dispose(); }
                bars.Clear(); setBody = null;
                foreach (var p in pagePanels) { Controls.Remove(p); DisposeTree(p); }
                if (setup != null) { Controls.Remove(setup); DisposeTree(setup); setup = null; }
                pagePanels.Clear(); galleryChips.Clear(); chipText.Clear(); foreach (var f in chipFont.Values) f.Dispose(); chipFont.Clear(); dlShown.Clear(); pageKits.Clear(); kits.Clear(); dlSame = null; chipRow = null; pourChip = starChip = moreChip = plusChip = null; starShown = false; behind.Clear(); linkChips.Clear();
                if (!scanning) suggestions = null;
                foreach (var f in new[] { fBody, fWord, fSmall, fTitle, fNav, fH2, fNavIcon, fLogoText, fCode, fVer }) f?.Dispose();

                Theme.Zoom = z;
                s = dpi * z;
                if (here != null && page == SettingsPage && before > 0) here.Scroll = (int)Math.Round(here.Scroll * s / before);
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
                if (find.Length > 0) dlSearch.Box.Text = find;
                if (wants.Length > 0) dlBox.Box.Text = wants;
                if (only != dlFilter.Index) { dlFilter.Index = only; ShowDownloads(); }
                if (asked.Length > 0) { searchKept = true; try { setSearch.Box.Text = asked; } finally { searchKept = false; } }
                tripDepth++;
                try
                {
                    ShowPage(page);
                    drive();
                    if (here != null) { if (here.Page == PGallery) gallery.Settle(here.Lists.Count > 0 ? here.Lists[0].down : 0, here.Lists.Count > 0 ? here.Lists[0].picked : null); PutBack(here); if (here.Page == PGallery) RefreshGallery(); }
                }
                finally { tripDepth--; }
                var keep = themeInView ? themeRow : zoomRow;   // the row just used, built again
                if (onSettings && keep != null) pagePanels[page].ScrollControlIntoView(keep);
                if (look != null) OpenLook(look.Request);   // built again at the new size, on the same file
                if (player != null) { player.BackColor = Theme.Bg; player.Bounds = Body; player.Rescale(s); player.BringToFront(); }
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
                if (LookOf.Zoom > cap) { LookOf.Zoom = cap; if (textPick != null) textPick.Index = TextSizeIndex(cap); }
                if (Math.Abs(now - was) > 0.001f || Math.Abs(LookOf.Zoom / 100f * now - Theme.Zoom) > 0.001f)
                {
                    Rebuild(LookOf.Zoom / 100f * mon, false);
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
            // bigger text makes a bigger first window: never one larger than the screen's work area
            if (!forTest && WindowState == FormWindowState.Normal)
            {
                var wa = Screen.FromControl(this).WorkingArea;
                if (Width > wa.Width || Height > wa.Height)
                {
                    var z = new Size(Math.Min(Width, wa.Width), Math.Min(Height, wa.Height));
                    Bounds = new Rectangle(Math.Max(wa.X, Math.Min(Left, wa.Right - z.Width)), Math.Max(wa.Y, Math.Min(Top, wa.Bottom - z.Height)), z.Width, z.Height);
                }
            }
        }

        readonly HashSet<PhoneWindow> waited = new HashSet<PhoneWindow>();
        internal void WaitFor(PhoneWindow phone)
        {
            closeAfter = phone;
            if (waited.Add(phone)) phone.FormClosed += (o, a) => { waited.Remove(phone); if (closeAfter == phone && !IsDisposed && IsHandleCreated) { closeAfter = null; BeginInvoke((Action)Close); } };
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (!forTest && !exiting && e.CloseReason == CloseReason.UserClosing)
            {
                // an edited picture that isn't saved: asked about first
                if (look != null && !look.MayLeave(() => Close())) { e.Cancel = true; return; }
                // files still on their way somewhere: the window goes now and closes itself when they've landed
                if (busy) { e.Cancel = true; closeWhenDone = true; Hide(); return; }
                // a phone is still being sent to: the window goes, and Refill with it once that one is closed
                if (PhoneWindow.Current is PhoneWindow phone)
                {
                    e.Cancel = true; Hide(); WaitFor(phone);
                    return;
                }
                bool converting; lock (cvJobs) converting = cvJobs.Any(j => j.Running);
                if (UpscaleWindow.Working)
                    using (var d = new DarkConfirm("Stop upscaling and close?", "A picture is still being made bigger. Closing stops it. The original stays as it is.", "Stop and close", s))
                        if (d.ShowDialog(this) != DialogResult.OK) { e.Cancel = true; return; }
                if (converting)
                    using (var d = new DarkConfirm("Stop converting and close?", "A conversion is still running. Closing stops it, and you'd have to start it again.", "Stop and close", s))
                        if (d.ShowDialog(this) != DialogResult.OK) { e.Cancel = true; return; }
            }
            timer.Stop(); upCts?.Cancel();
            if (!forTest) Updater.Opened(Application.ProductVersion);   // closed before the first tick: it did open
            try { if (quickOpen != null && !quickOpen.IsDisposed) quickOpen.Close(); } catch (Exception hid) { Log.Hidden(hid); }   // what it was asking about goes with Auto
            moveNote?.Dispose(); moveNote = null;
            devTimer?.Dispose(); devTimer = null; dragWatch?.Dispose(); dragWatch = null;
            try { lock (cvJobs) foreach (var j in cvJobs) try { j.Cts?.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } Converter.KillAllChildren(); } catch (Exception hid) { Log.Hidden(hid); }
            // give the stopped jobs a moment to remove their half-written files before the process goes
            for (int i = 0; !forTest && i < 30; i++) { bool left; lock (cvJobs) left = cvJobs.Any(j => j.Running); if (i == 0) Upscale.StopAll(); if (!left && !Upscale.Busy) break; System.Threading.Thread.Sleep(100); }   // no conversion program (or hidden Word) outlives Refill
            try { linkIdx?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }   // the watchers on the linked folders stop with the window
            linkIdx = null;
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            bool max = WindowState == FormWindowState.Maximized;
            st.Window = b.X + "," + b.Y + "," + (max ? -b.Width : b.Width) + "," + (max ? -b.Height : b.Height);
            NoteScreen(false);
            Save(false);
            if (HasRoot && !forTest && !exiting) Watcher.EnsureRunning();   // closing the window leaves the hidden watcher sorting
        }

        // which screen Refill was last on: the Quick Download window opens there
        void NoteScreen(bool save)
        {
            if (forTest || WindowState == FormWindowState.Minimized) return;
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            string at = QuickDl.FormatPos(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
            string name = "";
            try { name = QuickDl.CleanScreenName(Screen.FromHandle(Handle).DeviceName); } catch (Exception hid) { Log.Hidden(hid); }
            if (at == st.MainScreenAt && name == st.MainScreenName) return;
            st.MainScreenAt = at; st.MainScreenName = name;
            if (!save) return;
            // only these two: the rest of this window's settings may be older than what another Refill window saved
            try { Settings.Change(f => { f.MainScreenAt = at; f.MainScreenName = name; return true; }); } catch (Exception ex) { Log.Crash(ex); }
        }

        // moved without a drag (Win+Shift+arrow, a snap, a screen change): noted once it settles
        Timer moveNote;
        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (forTest || !IsHandleCreated || !Visible) return;
            if (moveNote == null) { moveNote = new Timer { Interval = 800 }; moveNote.Tick += (o, a) => { moveNote.Stop(); try { NoteScreen(true); } catch (Exception hid) { Log.Hidden(hid); } }; }
            moveNote.Stop(); moveNote.Start();
        }
        protected override void OnResizeEnd(EventArgs e)
        {
            sizing = false;
            base.OnResizeEnd(e);
            if (pagePanels.Count > 0) try { LayoutPages(); } catch (Exception ex) { Log.Crash(ex); }
            try { NoteScreen(true); } catch (Exception hid) { Log.Hidden(hid); }
        }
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
                TakeDlFocus();
                if (!forTest && st.Linked.Count > 0) LinkIdx.RefreshAsync();   // a rescan on start: what changed while Refill was closed
                LookUpdate(true);
                if (!forTest && NewsOk) BeginInvoke((Action)(() => { try { NewsAfterUpdate(); } catch (Exception ex) { Log.Crash(ex); } }));
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // a missing folder or drive is looked at again when the window comes back, every ten seconds while one is missing, and when a drive is plugged in
        System.Windows.Forms.Timer devTimer;
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            asleep = false; CapDirty();
            MixWindowBack();
            if (missed) { missed = false; BeginInvoke((Action)(() => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } })); }
            try { if (!forTest && linkIdx != null && linkIdx.AnyMissing) linkIdx.RefreshAsync(); } catch (Exception ex) { Log.Crash(ex); }
        }
        void DeviceChanged()
        {
            if (forTest || st.Linked.Count == 0) return;
            if (devTimer == null) { devTimer = new System.Windows.Forms.Timer { Interval = 1500 }; devTimer.Tick += (o, e) => { devTimer.Stop(); try { LinkIdx.RefreshAsync(); } catch (Exception ex) { Log.Crash(ex); } }; }
            devTimer.Stop(); devTimer.Start();   // a burst of messages is one rescan, after the drive has settled
        }

        public bool forTest;
        public bool FadeForTest;   // tests: page changes fade as on a real screen
        bool exiting;   // "Refill.exe --exit": close everything, don't restart the watcher   // the offscreen render never starts processes or touches the Run key

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Covered) return;   // no page switching behind the editor or the player
            if (e.Control && e.KeyCode == Keys.F && SetUp) { ShowPage(PHistory); search.Box.Focus(); e.Handled = true; }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D9 && SetUp) { int at = PageAt(e.KeyCode - Keys.D1); if (at >= 0) NavPress(at); e.Handled = true; }
        }

        void Save(bool tell = true)
        {
            try { st.Save(); } catch (Exception ex) { Log.Crash(ex); }
            if (tell) Native.TellChanged();   // the watcher reloads
        }

        bool missed;   // a tick passed while nobody could see the window: made up for when it is back

        void Tick()
        {
            if (!forTest) Updater.Opened(Application.ProductVersion);   // two seconds in and still here: an update waits to hear that
            hist.Refresh();
            // minimized or hidden: no lists are rebuilt and no folders counted until it is looked at again
            bool seen = forTest || Visible && WindowState != FormWindowState.Minimized;
            if (!seen) missed = true;
            bool changed = seen && hist.Version != seenVersion;
            if (seen) RefreshMoves(false);
            if (++ticks % 5 == 0 && page == 0 && seen) RefreshCards(false);
            if (ticks % 3 == 0 && (page == 0 || page == PHistory) && SetUp && Visible && WindowState != FormWindowState.Minimized) LookForGone(hist.All);   // deleted in Explorer
            if (!forTest && ticks % 5 == 2 && linkIdx != null && linkIdx.AnyMissing) linkIdx.RefreshAsync();
            if (SetUp && seen) TickPages(changed);
            if (seen) TickSetup();
            if (upState != Up.None ? ticks % 5 == 0 : ticks % 30 == 0) if (seen) LookUpdate(false);
            if (!forTest) TakeOsu();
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
            p.Controls.Add(new SLabel { Text = title, Font = fTitle, ForeColor = Theme.Text, AutoSize = true, Location = new Point(0, 0), BackColor = Theme.Bg, UseMnemonic = false, Flush = true });
            sub = new SLabel { Flush = true, Text = subtitle ?? "", Font = fSmall, ForeColor = Theme.Sub, AutoSize = false, Size = new Size(c.Width, S(28)), Location = new Point(0, S(39)), AutoEllipsis = true, BackColor = Theme.Bg, UseMnemonic = false, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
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

        // a button beside a page's title stands on the title's own middle line, on every page and at every text size
        void OnTitle(Control c, int scrolled = 0) => c.Top = fTitle.Height / 2 + S(1) - c.Height / 2 + scrolled;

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
            try { Process.Start(EnginePacks.SystemTool("explorer.exe"), "/select,\"" + path + "\"")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        internal static string Short(string path)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Paths.Under(path, home) ? "~" + Paths.Full(path).Substring(home.TrimEnd('\\').Length) : path;
        }

        string FolderLabel(string path) => Paths.Same(path, Paths.Downloads) ? "Downloads" : Short(path);

        // ------------------------------------------------------------ Home
        // Minibar's Pause / Resume (Refill.exe --pause / --resume) changed settings.ini: take on the new pause
        // a rule added from the watcher's "Always" popup (or another window): shown on the Folders page straight away, and kept
        // here so this window's next save doesn't drop it
        bool TakeInRules(Settings f)
        {
            string Key(Settings x) => string.Join("\n", x.Rules.Select(r => r.Pack())) + "\n--\n" + string.Join("\n", x.NeverTouch) + "\n--\n" + string.Join("\n", x.SmartRules.Select(r => r.Pack()));
            if (Key(f) == Key(st)) return false;
            st.Rules.Clear(); st.Rules.AddRange(f.Rules);
            st.SmartRules.Clear(); st.SmartRules.AddRange(f.SmartRules);
            st.NeverTouch.Clear(); st.NeverTouch.AddRange(f.NeverTouch);
            RefreshRules();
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
            power.On = st.On && !paused; power.Paused = paused;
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
                power.Sub = "Watching " + where + " · sorts " + (st.WaitMinutes == 0 ? "right" : WaitText(st.WaitMinutes)) + " after a download";
            }
            else
            {
                power.Title = "Refill is off";
                power.Sub = "New downloads stay put. Sort now still works.";
            }
            resumeBtn.Visible = paused; LayoutHome();
            if (autoT != null) autoT.On = st.On;
            power.Invalidate();
            ShowHomeSub();
            if (pauseLbl != null)
                pauseLbl.Text = !paused ? (st.On ? "Not paused." : "Refill is switched off on Home.") :
                    st.PausedUntil == DateTime.MaxValue ? "Paused until you resume." : "Paused until " + st.PausedUntil.ToLocalTime().ToString("HH:mm") + ".";
        }

        static string WaitText(double min) =>
            min == 0 ? "None" : min == 60 ? "1 hour" : min < 1 ? (int)Math.Round(min * 60) + " seconds" : min == 1 ? "1 minute" : min.ToString("0.#") + " minutes";

        // counted away from the window: a folder with thousands of files, or on a sleeping drive, takes a while
        int cardsAsked;
        void RefreshCards(bool wait = true)
        {
            if (wait || forTest) { cardsAsked++; ShowCards(CountCards(MyTypes.ToList())); return; }
            int ask = ++cardsAsked; var mine = MyTypes.ToList();
            Task.Run(() => { try { return CountCards(mine); } catch (Exception ex) { Log.Crash(ex); return null; } })
                .ContinueWith(t => { if (t.Result != null && ask == cardsAsked && !IsDisposed) ShowCards(t.Result); }, UiTasks.Here);
        }

        List<FolderCards.Card> CountCards(List<CustomType> mine)
        {
            var list = new List<FolderCards.Card>();
            int Count(Kind k)
            {
                string dir = SetUp ? st.TargetDir(k) : "";
                try { if (Directory.Exists(dir)) return k == Kind.Folders ? Directory.EnumerateDirectories(dir).Count() : Directory.EnumerateFiles(dir).Count(); } catch (Exception hid) { Log.Hidden(hid); }
                return -1;
            }
            foreach (var k in Kinds.All)
            {
                if (k == Kind.Logos || k == Kind.PFPs) continue;   // counted in the Images card
                int n = Count(k);
                if (k == Kind.Images)
                    foreach (var sub in new[] { Kind.Logos, Kind.PFPs })
                        if (!Paths.Same(st.TargetDir(sub), st.TargetDir(Kind.Images))) { int m = Count(sub); if (m >= 0) n = Math.Max(n, 0) + m; }
                if (n <= 0) continue;   // nothing in it: no tile
                list.Add(new FolderCards.Card { Kind = k, Name = st.Name(k), Path = SetUp ? st.TargetDir(k) : "", Count = n, On = st.Types[k].On });
            }
            foreach (var c in mine)
            {
                string dir = SetUp ? st.CustomDir(c) : "";
                int n = -1;
                try { if (Directory.Exists(dir)) n = Directory.EnumerateFiles(dir).Count(); } catch (Exception hid) { Log.Hidden(hid); }
                if (n <= 0) continue;
                list.Add(new FolderCards.Card { Kind = Kind.Custom, Name = c.Name, Path = dir, Count = n, On = c.On });
            }
            return list;
        }

        void ShowCards(List<FolderCards.Card> list)
        {
            cards.SetCards(list);
            LayoutHome();
        }

        // ------------------------------------------------------------ History
        void BuildHistory()
        {
            var p = NewPage("History", "", out histSub);
            undoTodayBtn = Btn(p, "Undo today", p.Width - S(124) - S(11), 0, S(124), UndoToday, false, true);
            OnTitle(undoTodayBtn);
            search = new DarkBox(s) { Location = new Point(0, S(72)), Size = new Size(p.Width - S(14), S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            search.Box.HandleCreated += (o, e) => Ux.Cue(search.Box, "Search by name, folder, reason or website");
            search.Box.TextChanged += (o, e) => RefreshMoves(true);
            search.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape && search.Box.Text.Length > 0) { search.Box.Text = ""; e.SuppressKeyPress = true; } };
            p.Controls.Add(search);
            goneBtn = Btn(p, "Remove all deleted", p.Width - S(11) - S(176), S(72), S(176), RemoveAllGone, false, true);
            goneBtn.Height = search.Height; goneBtn.Visible = false;
            list = new MoveList(s) { ShowGone = true, Location = new Point(0, S(122)), Size = new Size(p.Width, p.Height - S(122)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            list.FolderName = k => st.Types.ContainsKey(k) ? st.Name(k) : "";
            list.Act += (m, a) => { if (a == "remove") TakeOff(list, new List<MoveRecord> { m }); else OnMoveAct(m, a); };
            list.FileKeys += ListFileKeys;
            LooksAt(() => list, r => (r.Tag as MoveRecord)?.Now);
            list.Menu += (it, pt) => { if (it.Tag is MoveRecord mr) MovesMenu(list, mr); };
            p.Controls.Add(list);
            // the same Clear as Home's: off the list with Undo, files are never touched
            int cw;
            using (var measure = Theme.Word(10f)) cw = Ux.Wide("Clear", measure) + S(34);
            histClearBtn = Btn(p, "Clear", undoTodayBtn.Left - S(4) - cw, 0, cw, ClearHistory, false, true);
            histClearBtn.Height = undoTodayBtn.Height; histClearBtn.Visible = false;
            OnTitle(histClearBtn);
            OnTitle(ViewBtn(p, list, "history", histClearBtn.Left - S(4) - S(166), 0));
        }

        int sortedToday;
        void ShowHomeSub() => homeSub.Text = !SetUp ? "" : (sortedToday == 0 ? "Nothing sorted today yet" : sortedToday == 1 ? "1 file sorted today" : sortedToday + " files sorted today") + " · sorting into " + Short(st.FilesRoot);

        void RefreshMoves(bool force)
        {
            int v = hist.Version;
            if (!force && v == seenVersion) return;
            seenVersion = v;
            var known = hist.All;
            History.MarkMovedOn(known);
            LookForGone(known);
            var all = known.Where(m => m.Hidden < 2 && (!m.Removed || Gone.IsThere(m.Now))).Reverse().ToList();
            string q = search?.Box.Text.Trim() ?? "";
            var shown = q.Length == 0 ? all : all.Where(m =>
                (m.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (m.Reason ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (m.Site ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                Path.GetFileName(Path.GetDirectoryName(m.To ?? "") ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            list.Find = q.Length > 0 ? new[] { q } : null;
            list.SetRows(shown);
            histShown = shown;
            histClearBtn.Visible = shown.Any(m => m.State != MoveState.Failed);
            list.Empty = q.Length == 0 ? "Nothing sorted yet." : "Nothing matches \"" + q + "\".";
            int done = all.Count(m => m.State == MoveState.Done);
            histSub.Text = all.Count == 0 ? "Every move Refill makes shows up here, with Undo." :
                done + (done == 1 ? " file" : " files") + " sorted · drag a file out to copy it into Discord or a folder";
            recent.SetRows(all.Where(m => m.Hidden == 0 && m.State != MoveState.Failed && !MoveList.IsGone(m)).Take(20));
            ShowClearBtn(recent.Count > 0);
            ShowGoneBtn(all.Any(MoveList.IsGone));
            var today = DateTime.Now.Date;
            int n = all.Count(m => m.State == MoveState.Done && m.When.ToLocalTime().Date == today);
            sortedToday = n; ShowHomeSub();
            undoTodayBtn.Enabled = n > 0 && !busy;
            if (page == 0) RefreshCards();
        }

        // ---- files that are gone
        IEnumerable<string> FileRoots() => new[] { st.FilesRoot, st.UniFolder }.Concat(st.WatchedFolders()).Concat(st.Linked.Select(f => f.Path)).ToList();

        // off the window's thread; the lists fill again when something came or went
        void LookForGone(IReadOnlyList<MoveRecord> all)
        {
            if (forTest) return;
            Gone.Roots = FileRoots;
            bool first = !goneAsked; goneAsked = true;
            var paths = new HashSet<string>(all.Select(m => m.Now).Where(p => !string.IsNullOrEmpty(p)), StringComparer.OrdinalIgnoreCase);
            var look = Gone.Look(paths, () => { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { try { if (!IsDisposed && SetUp) GoneFound(); } catch (Exception ex) { Log.Crash(ex); } })); });
            if (first) look.Wait(80);   // the first list of a start comes without the deleted ones when the disk is quick
        }
        bool goneAsked;
        void GoneFound()
        {
            // a file that is back (Undo, the Recycle Bin, copied there again) is on the list again
            var back = hist.All.Where(m => m.Removed && Gone.IsThere(m.Now)).Select(m => m.Id).ToList();
            if (back.Count > 0) Task.Run(() => hist.Remove(back, false));
            RefreshMoves(true);
        }
        public void GoneForTest() { Gone.Roots = FileRoots; Gone.Look(hist.All.Select(m => m.Now).ToList(), () => { }).Wait(); GoneFound(); }

        void ShowGoneBtn(bool any)
        {
            goneBtn.Visible = any;
            search.Width = (any ? goneBtn.Left - S(8) : goneBtn.Right - S(3)) - search.Left;
        }
        void RemoveGone(List<MoveRecord> which)
        {
            var ids = which.Where(MoveList.IsGone).Select(m => m.Id).ToList();
            Task.Run(() => hist.Remove(ids, true)).ContinueWith(_ => { if (!IsDisposed) RefreshMoves(true); }, UiTasks.Here);
        }
        void RemoveAllGone() => RemoveGone(hist.All.Where(m => !m.Removed).ToList());

        // off a list, never the file. Home's recent moves: hidden there only. History: gone from both. The note takes it back
        void TakeOff(MoveList from, List<MoveRecord> which, string said = null)
        {
            if (which.Count == 0) return;
            bool home = from == recent;
            var gone = home ? new List<string>() : which.Where(MoveList.IsGone).Select(m => m.Id).ToList();
            var others = which.Where(m => !gone.Contains(m.Id) && m.Hidden < (home ? 1 : 2)).ToList();
            var was = others.GroupBy(m => m.Hidden).Select(g => (g.Key, ids: g.Select(m => m.Id).ToList())).ToList();
            var ids = others.Select(m => m.Id).ToList();
            Action<Action> change = job =>
            {
                if (forTest) { job(); RefreshMoves(true); }
                else Task.Run(job).ContinueWith(_ => { if (!IsDisposed) RefreshMoves(true); }, UiTasks.Here);
            };
            change(() => { hist.Hide(ids, home ? 1 : 2); hist.Remove(gone, true); });
            Offer(said ?? (which.Count == 1 ? "Removed " + Clip(which[0].Name) : "Removed " + which.Count + " from the list"),
                () => change(() => { foreach (var g in was) hist.Hide(g.ids, g.Key); hist.Remove(gone, false); }));
        }
        List<MoveRecord> histShown = new List<MoveRecord>();
        // what is on the list (a search narrows it); what failed stays, as on Home
        void ClearHistory() => TakeOff(list, histShown.Where(m => m.State != MoveState.Failed).ToList(), "Cleared History");
        public void ClearHistoryForTest() => ClearHistory();
        void ClearRecent() => TakeOff(recent, hist.All.Where(m => m.Hidden == 0 && !m.Removed && m.State != MoveState.Failed).ToList(), "Cleared Recent moves");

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
            foreach (var c in MyTypes.Where(c => c.On && !Paths.Same(st.CustomDir(c), Path.GetDirectoryName(m.To))))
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
                if (closingQuietly) return;
                var rule = Engine.SuggestRule(m, kind, custom);
                if (st.Rules.Any(r => r.BySite == rule.BySite && string.Equals(r.Pattern, rule.Pattern, StringComparison.OrdinalIgnoreCase))) return;
                string to = st.FolderName(kind, custom);
                using (var d = new DarkConfirm("Always do this?", "Moved to " + to + ". Send files " + rule.Describe() + " there from now on?\n\nYou can change the pattern next, and remove the rule any time at the end of the Folders page.", "Always", s, "Just this once"))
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
        bool closingQuietly;   // closed while the job ran, and it went well: nothing left to tell
        public void WorkForTest(Func<string> job, Action<string> done, bool closed) { Work(job, done); closeWhenDone = closed; }
        public bool ClosingQuietlyForTest => closingQuietly;
        void Work(Func<string> job, Action<string> done)
        {
            if (busy) { if (!forTest) DarkDialog.Tell(this, "Still working", "Wait for the last file job to finish, then try again.", s); return; }
            busy = true;
            UseWaitCursor = true;
            Task.Run(() => { try { return job(); } catch (Exception ex) { Log.Crash(ex); return ex.Message; } })
                .ContinueWith(t =>
                {
                    busy = false;
                    UseWaitCursor = false;
                    RefreshMoves(true);
                    RefreshCards();
                    Native.TellChanged();
                    // done still runs (it also tidies up and keeps things); only its message of success is left out
                    closingQuietly = closeWhenDone && string.IsNullOrEmpty(t.Result);
                    try { done(t.Result); } finally { closingQuietly = false; }
                    if (closeWhenDone) { closeWhenDone = false; Close(); }
                }, UiTasks.Here);
        }

        // ------------------------------------------------------------ Folders
        // ------------------------------------------------------------ drop files on the window to sort them
        internal static bool TakesDrops = true;   // tests: off, telling Windows about hundreds of controls can take it a minute
        void HookDrop(Control c)
        {
            c.AllowDrop = TakesDrops;
            c.DragEnter -= OnDragEnter; c.DragEnter += OnDragEnter;
            c.DragOver -= OnDragOver; c.DragOver += OnDragOver;
            c.DragLeave -= OnDragLeave; c.DragLeave += OnDragLeave;
            c.DragDrop -= OnDragDrop; c.DragDrop += OnDragDrop;
            foreach (Control k in c.Controls) HookDrop(k);
        }

        // one place decides what a drop does, by the page under the cursor: on Convert, files join the queue; elsewhere they are sorted
        // (it used to be both, because the Convert page's own handler and this one were on the same controls, so files were sorted
        // as well as queued: found Dec 18)
        DropBanner banner;
        Timer dragWatch;
        int dragSeen;
        bool OnConvert => SetUp && page == ConvertPage && st.Cv.On;
        public string BannerForTest => banner != null && banner.On ? banner.Text2 : null;

        void SayDrop(string t) { if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); } banner.Say(t); WatchDrag(); }
        void WatchDrag()
        {
            dragSeen = Environment.TickCount;
            if (dragWatch == null) { dragWatch = new Timer { Interval = 200 }; dragWatch.Tick += (o, e) => { if (Environment.TickCount - dragSeen > 450) EndDrag(); }; }
            dragWatch.Start();   // runs only while something is being dragged over the window
        }
        void EndDrag() { dragWatch?.Stop(); banner?.Away(); EndPills(); StarDragEnd(); GroupDragEnd(); cvDrop?.Over(false); if (gallery?.DropOn != null) { gallery.DropOn = null; gallery.Invalidate(); } }
        void OnDragOver(object o, DragEventArgs e) { dragSeen = Environment.TickCount; e.Effect = DragEffectFor(e); }
        void OnDragLeave(object o, EventArgs e) { dragSeen = Environment.TickCount - 300; }   // the watch clears it a moment later unless another control takes the drag

        DragDropEffects DragEffectFor(DragEventArgs e)
        {
            if (PillDrag(e, out var onPill, out _)) return onPill;
            if (StarDrag(e, out var onStar, out _)) return onStar;
            if (GroupDrag(e, out var onGroup, out _)) return onGroup;
            if (GalleryDragEffect(e, out var inGallery, out _)) return inGallery;
            if (!SetUp) return DragDropEffects.None;
            if (page == OsuPage) return OsuDragEffect(e);
            if (OnConvert) return e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            if (page == PDownloads && DroppedLinks(e.Data).Count > 0) return DragDropEffects.Copy;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop) && DroppedLinks(e.Data).Count > 0) return DragDropEffects.Copy;
            return !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
        }

        void OnDragEnter(object o, DragEventArgs e)
        {
            e.Effect = DragEffectFor(e);
            if (e.Effect == DragDropEffects.None) return;
            bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
            if (PillSayForTest != null) return;   // on a pill: it has said it by the pointer
            if (starDrop != null) return;   // and on a starred folder
            if (page == PFolders && groupGrid != null && groupGrid.DropOn >= 0) return;   // or on a group
            if (page == PGallery && GalleryDragEffect(e, out _, out var into)) { if (into != null) SayDrop(e.Effect == DragDropEffects.Move ? "Drop to move here" : "Drop to copy here"); return; }
            if (page == OsuPage) { SayDrop(OsuDropSay(e.Data)); return; }
            if (OnConvert) { int n = (e.Data.GetData(DataFormats.FileDrop) as string[])?.Length ?? 0; cvDrop?.Over(true, n); SayDrop("Drop to convert"); }
            else if (!files || page == PDownloads && DroppedLinks(e.Data).Count > 0) SayDrop("Drop to download");
            else SayDrop("Drop to sort");
        }

        public void DragEnterNoEndForTest(IDataObject d) { var e = new DragEventArgs(d, 0, 0, 0, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None); OnDragEnter(this, e); }
        public DragDropEffects DragDropForTest(IDataObject d) { var e = new DragEventArgs(d, 0, 0, 0, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None); OnDragDrop(this, e); return e.Effect; }

        void OnDragDrop(object o, DragEventArgs e)
        {
            if (PillDrop(e)) { EndDrag(); return; }   // before EndDrag, which closes the opened list
            if (StarDrop(e)) { EndDrag(); return; }
            if (GroupDrop(e)) { EndDrag(); return; }
            EndDrag();
            if (GalleryDrop(e)) return;
            if (page == OsuPage && SetUp) { OsuDrop(e); return; }   // used by the page, never sorted
            if (OnConvert)
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] cf) DropOnConvert(cf);
                return;
            }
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
                    else if (d.Verdict == Verdict.Leave && d.Ask != null) Groups.Ask(f, d.Ask);
                    leftList.Add(Path.GetFileName(f) + ": " + (d.Verdict == Verdict.Move ? "couldn't move it" : d.Why));
                }
                return null;
            }, _ =>
            {
                if (leftList.Count == 0) return;   // all sorted: History and Home show them
                if (closingQuietly && !leftList.Any(x => x.EndsWith("couldn't move it"))) return;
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
                if (closingQuietly) return;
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
            string f = FolderPicker.Pick(this, "Pick your files folder", HasRoot ? st.FilesRoot : Paths.DefaultFilesRoot);
            if (f == null) return;
            if (!Allowed(f, out string why) && !(SetUp && Paths.Same(f, st.FilesRoot))) { DarkDialog.Tell(this, "Can't use that folder", why, s); return; }
            UseFilesRoot(f);
        }

        // ------------------------------------------------------------ Settings
        // ------------------------------------------------------------ Settings
        int SettingsMaxW => S(1120);   // past this the rows only get longer, so wide windows keep a comfortable column
        // the Settings column: as wide as the page up to SettingsMaxW, and centred in the space beside the menu
        Rectangle SettingsColumn(Rectangle c)
        {
            int w = Math.Min(c.Width, SettingsMaxW);
            return new Rectangle(c.X + Math.Max(0, (c.Width - w) / 2), c.Y, w, c.Height);
        }
        public Rectangle SettingsColumnForTest { get { var b = pagePanels[SettingsPage].Bounds; var col = SettingsColumn(new Rectangle(0, 0, setContentW, b.Height)); return new Rectangle(b.X + col.X, b.Y, col.Width, b.Height); } }

        // the width a page's rows can use: its client area, less the scroll bar where the client area still counts it (Mono)
        static readonly bool OnMono = Type.GetType("Mono.Runtime") != null;
        internal static int PageRoom(ScrollableControl p) => p.ClientSize.Width - (OnMono && p.VerticalScroll.Visible && p.ClientSize.Width >= p.Width ? SystemInformation.VerticalScrollBarWidth : 0);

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

        // ------------------------------------------------------------ theme: Dark / OLED (Settings > Theme), switched live
        Segmented themePick; Control themeRow;
        public Segmented ThemePickForTest => themePick;
        public Toggle TrayToggleForTest => trayT;
        public SwatchRow SwatchesForTest => SectionForTest("appearance")?.Controls.OfType<SwatchRow>().FirstOrDefault();
        public void ScrollToThemeForTest() { SelectSection("appearance", false, false); var p = SectionForTest("appearance"); p.AutoScrollPosition = new Point(0, themeRow.Top - p.AutoScrollPosition.Y - S(110)); }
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
                Behind(() =>
                {
                    var oldP = Theme.P;
                    Theme.SetMode(m);
                    RethemeQuick(oldP, Theme.Accent);
                    BackColor = Theme.Bg;
                    if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
                    Rebuild(Theme.Zoom, true);   // every page is built again with the new colours
                    SyncGlass();
                });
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
                if (run != null) return false;   // Setup shows its own look; this one is put on when it closes
                if (!modeChanged && !accentChanged) return false;
                Behind(() =>
                {
                    var oldP = Theme.P; var oldAccent = Theme.Accent;
                    Theme.SetAccent(acc.Length > 0 && Theme.TryHex(acc, out var c) ? c : Theme.DefaultAccent);
                    Theme.SetMode(m);
                    RethemeQuick(oldP, oldAccent);
                    Theme.FreshIcons();
                    BackColor = Theme.Bg;
                    if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
                    Rebuild(Theme.Zoom, true);   // every page, the Theme picker and the colour swatches included
                    SyncGlass();
                });
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }

        // ------------------------------------------------------------ the files folder, changed on the Folders page
        void UseFilesRoot(string f)
        {
            try { Directory.CreateDirectory(f); }
            catch (Exception ex) { DarkDialog.Tell(this, "Can't use that folder", ex.Message, s); return; }
            st.FilesRoot = Paths.Full(f);
            Save();
            RebuildFolders();
            RefreshStatus();
            ShowPage(page);
        }

        // ------------------------------------------------------------ nav
        // the kit's rows: from 72 down in steps of 40, 34 high, 8 in from the edge folded and 12 open
        int NavPad => (int)Math.Round(S(8) + S(4) * NavOpen);
        // (the rows and their pitch are in MainWindow.Manage.cs)
        public RectangleF NavLensForTest => NavLens(NavLensAt(page));
        public Rectangle NavChosenForTest => NavItem(page);
        // 0 = folded, 1 = open; follows the width while it slides, so the header glyph and the wordmark move with it
        double NavOpen => Math.Max(0, Math.Min(1, (NavW - NavSlim) / (double)Math.Max(1, NavFull - NavSlim)));
        // the header: the Refill glyph on a hover pill. Folded it sits in the middle; open it slides left beside the
        // "Refill" wordmark. A click folds or opens the menu.
        int LogoY => CapH + S(8);   // the logo row's top, 36 high, inside the menu's box
        const int NavGap = 4, NavRound = 16;   // the box: close to the window's edge, as round as the cards
        RectangleF NavBox => new RectangleF(S(NavGap), CapH, NavW - 2 * S(NavGap), ClientSize.Height - CapH - S(NavGap));
        Rectangle FoldBox
        {
            get
            {
                int w = S(36), x = (int)Math.Round(Ease.Lerp((NavW - w) / 2.0, S(12) + S(6) * NavOpen - S(4), NavOpen));
                return new Rectangle(x, LogoY, w, w);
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
        public Rectangle NavItemForTest(int i) => NavItem(i);
        Rectangle VersionRect => new Rectangle(0, ClientSize.Height - S(32), NavW, S(18));   // the higher of the two looks (glass)
        bool VersionFits => !SetUp || !UpdateShown && Math.Max(NavItem(SettingsPage).Bottom, StarsBottom) <= VersionRect.Top;
        public bool VersionFitsForTest => VersionFits;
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
                Ux.Text(e.Graphics, e.ToolTipText, TipFont(TipScale(e.AssociatedControl)), e.Bounds, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            };
            return t;
        }

        // the side menu's tips at the scale of the screen the window is on (not the main screen's), and the zoom
        static float TipScale(Control c)   // c: the control it is for
        {
            return Screens.SystemDpi / 96f * Theme.Zoom;   // Theme.Zoom already has this screen's scale in it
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
            Hints.Set(navTip, this, "");
            if (!Anim.Enabled || !Visible || forTest) { navAnim = null; navT?.Snap(1); LayoutPages(); Invalidate(); return; }
            navFrom = from; navTo = fold ? NavSlim : NavFull;
            if (navT == null) navT = new Tween(1, NavStep);
            navT.Snap(0);
            navT.To(1, 180);   // the kit's sidebar fold: 180 ms at the Snappy pace (x .65), as its Anim.To("nav", .., 180)
        }

        void NavStep()
        {
            bool end = !navT.Running && navT.Value >= 1;
            CapDirty(); navAnim = end ? (int?)null : (int)Math.Round(Ease.Lerp(navFrom, navTo, navT.Value));
            LayoutPages(end);
            Invalidate();
            Update();
        }

        public int PageAtForTest(int slot) => PageAt(slot);

        void ShowPage(int i) => Trip(() => ToPage(i));
        void ToPage(int i)
        {
            if (i == PRules) { ShowPage(PFolders); RefreshRules(); ScrollToRules(); return; }
            int was = page;
            page = i;
            if (InManage(i) && was != i && !ManageOpen) OpenManage(true, false);   // a jump to a page inside opens the group round it
            if (pillT == null) pillT = new Tween(NavSlot(i), () => Invalidate(new Rectangle(0, 0, NavW, ClientSize.Height)));
            pillT.To(NavSlot(i), Kit.Slide);   // the kit's highlight glides 260 ms
            bool ready = SetUp;
            // big update: the old page goes away first, then the new one comes in. 2.0.3 could leave the Folders page's pixels
            // beside an empty Settings card: the switch did a lot of work (every history row rebuilt) before anything painted,
            // and the fade's snapshot of a scrolled page can come out without its rows
            for (int k = 0; k < pagePanels.Count; k++) if (k != i) pagePanels[k].Visible = false;   // (not asked first: Visible reads false for all of them while the window is hidden)
            setup.Visible = run != null;
            if (ready && i == PDownloads) ShowSaved();   // filled before it is seen
            if (i >= 0 && i < pagePanels.Count) pagePanels[i].Visible = ready;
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
            // the side menu: a box like the cards', under the strip
            DrawCap(g);
            if (Covered) return;   // quick look and the player hide the rest
            var nb = NavBox;
            Kit.Fill(g, nb, S(NavRound), Theme.Nav);
            Kit.Stroke(g, new RectangleF(nb.X + .5f, nb.Y + .5f, nb.Width - 1, nb.Height - 1), S(NavRound), Theme.Border, Math.Max(1, s));
            bool narrow = NavNarrow;
            double open = NavOpen;
            var fb = FoldBox;
            // the logo row: the whole row lights with the accent at 14% on hover (radius 10)
            var row = new RectangleF(NavPad, LogoY, NavW - 2 * NavPad, S(36));
            double lh = NavHover(FoldIndex);
            if (lh > 0) Kit.Fill(g, row, S(10), Kit.Alpha(Theme.Accent, .14 * lh));
            Theme.DrawGlyphLogo(g, new RectangleF(fb.X + (fb.Width - S(28)) / 2f, fb.Y + (fb.Height - S(28)) / 2f, S(28), S(28)), Theme.LogoInk);
            if (open > 0.08)
            {
                // the wordmark (16 px bold), cut at the menu's edge while it slides
                var tr = new Rectangle(fb.Right + S(6), fb.Y, Math.Max(0, NavW - fb.Right - S(12)), fb.Height);
                if (tr.Width > 0)
                    Ux.Text(g, "Refill", fLogoText, tr, Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (SetUp)
            {
                // the chosen page: Inner with an Edge outline, radius 10, gliding between rows
                NavPill(g, NavLens((pillT == null ? NavSlot(page) : pillT.Value) + NavDrift));
                foreach (int i in NavRows())
                {
                    var r = NavItem(i);
                    double h = NavHover(i);
                    bool here = NavOn(i);
                    var cut = g.Save();
                    if (InManage(i)) g.SetClip(ManageDrawer, CombineMode.Intersect);
                    var gs = KitFeel.ScaleAbout(g, r, NavGrow(i));
                    if (!here && h > 0) Kit.Fill(g, r, S(10), Kit.Alpha(Theme.Accent, .12 * h));
                    Color nc = here ? Theme.Text : Kit.Mix(Theme.Sub, Theme.Text, h);
                    Color ic = here ? Theme.AccentText : nc;
                    // 16 px line icons, centred when folded and 10 in from the row's edge when open
                    int box = S(16);
                    var ib = new Rectangle((int)Math.Round(r.X + (r.Width - box) / 2.0 * (1 - open) + S(10) * open), r.Y + (r.Height - box) / 2, box, box);
                    if (Icons.Has(NavGlyph(i))) Icons.Draw(g, NavGlyph(i), ib, ic, box, 0.1f, 1.6f * s);
                    else Icons.Glyph(g, NavGlyph(i), fNavIcon, ib, ic);
                    if (open > 0.08) Kit.Label(g, NavName(i), fNav, new RectangleF(r.X + S(36), r.Y, Math.Max(0, r.Width - S(38)), r.Height), nc, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    if (i == ManageRow && open > .5) using (var pen = new Pen(nc, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(pen, ManageChevron(r));
                    DrawSetupCount(g, i, r, open);
                    g.Restore(gs); g.Restore(cut);
                }
                DrawStars(g);
                DrawUpdate(g);
            }
            // the version, small and dim, centred at the bottom; a short window with every page has no room, so it gives way
            if (VersionFits) Ux.Text(g, "v" + Application.ProductVersion, fVer, VersionRect, Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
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
            int arrow = CapAt(e.Location), before = capOver;
            CapHover(arrow == BackArrow || arrow == ForwardArrow ? arrow : 0);
            int h = -1;
            h = NavHit(e.Location);
            if (h < 0 && FoldBox.Contains(e.Location)) h = FoldIndex;
            bool onStar = h < 0 && SetUp && StarHover(e.Location);
            if (!onStar && starHover != null) StarHover(new Point(-1, -1));
            bool onUpdate = h < 0 && !onStar && UpdateHover(e.Location);
            if (!onUpdate && upOver) UpdateHover(new Point(-1, -1));
            if (onStar || onUpdate) Cursor = Cursors.Hand; else if (h < 0 && hoverNav == -1) Cursor = Cursors.Default;
            if (h != hoverNav)
            {
                if (hoverNav != -1) NavFeel(hoverNav).Leave();
                hoverNav = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                if (h != -1) NavFeel(h).Enter();
                Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
                // folded: the page's name shows beside its icon; the header says what a click does
                navTip.Hide(this);
                Hints.Set(navTip, this, TipFor(h));
            }
            else if (capOver != before) { navTip.Hide(this); Hints.Set(navTip, this, CapTip(capOver)); }
        }

        string TipFor(int h) => h == FoldIndex ? (st.NavFold ? "Expand sidebar" : "Collapse sidebar") : NavNarrow && (h == ManageRow || h >= 0 && h < pages.Length) ? NavName(h) : "";

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (upOver) UpdateHover(new Point(-1, -1)); if (starHover != null) StarHover(new Point(-1, -1)); if (capOver == BackArrow || capOver == ForwardArrow) CapHover(0); if (hoverNav != -1) { NavFeel(hoverNav).Leave(); hoverNav = -1; Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); } }

        int navDown = -1;
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && capOver > 0) { capDown = capOver; CapDirty(); return; }
            starDown = starHover; upDown = upOver && e.Button == MouseButtons.Left;
            if (e.Button != MouseButtons.Left || hoverNav == -1) return;
            navDown = hoverNav;
            if (navDown != FoldIndex) NavFeel(navDown).Down();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int arrow = capDown; capDown = 0;
            if (arrow > 0) { CapDirty(); if (e.Button == MouseButtons.Left && CapAt(e.Location) == arrow && CanBrowse(arrow == BackArrow ? -1 : 1)) Browse(arrow == BackArrow ? -1 : 1); return; }
            int down = navDown; navDown = -1;
            if (down >= 0 && down != FoldIndex) NavFeel(down).Up();
            bool upWas = upDown; upDown = false;
            if (upWas && e.Button == MouseButtons.Left && UpdateShown && UpdateRect.Contains(e.Location)) { UpdatePress(); return; }
            if (SetUp && down < 0 && NavHit(e.Location) < 0 && StarAt(e.Location) != null) { StarPress(e.Location, e.Button); return; }
            if (e.Button != MouseButtons.Left) return;
            if (FoldBox.Contains(e.Location)) { FoldNav(!st.NavFold); return; }
            int at = NavHit(e.Location);
            if (at >= 0) { NavFeel(at).Fire(); NavPress(at); }
        }

        // for the offscreen layout check (tests --render)
        public void ShowPageForTest(int i) => ShowPage(i);
        public Settings StateForTest => st;
        public DragDropEffects DragEnterForTest(IDataObject d) { var e = new DragEventArgs(d, 0, 0, 0, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None); OnDragEnter(this, e); EndDrag(); return e.Effect; }
        public List<string> DroppedLinksForTest(IDataObject d) => DroppedLinks(d);
        public void SearchForTest(string q) => search.Box.Text = q;
        public void ScrollFoldersForTest() { foldersPage.AutoScrollPosition = new Point(0, 2000); }
    }
}
