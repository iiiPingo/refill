using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The extra sidebar pages: Gallery, Clean up, Left alone, Rules, Stats
    partial class MainWindow
    {
        public List<string> CleanRootsForTest;   // the offscreen render scans temp folders, never his Downloads
        const int PFolders = 2, PGallery = 3, PStats = 4, PRules = 5, PCleanup = 6, PLeft = 7, PHistory = 8, PEveryday = 12, PSetup = 13;   // sidebar order (PDownloads = 1)

        // Gallery
        GalleryView gallery; Label gallerySub; string galleryFilter = "all"; readonly List<FlatBtn> galleryChips = new List<FlatBtn>(); readonly Dictionary<FlatBtn, Font> chipFont = new Dictionary<FlatBtn, Font>(); FlatBtn pourChip, starChip; bool pourShown = true, starShown;
        VideoPlayer player;
        public string PourFolderForTest;
        public List<DlItem> GalleryDownloadsForTest;   // the Gallery's Downloads chip in tests: these instead of the real downloads list   // the offscreen render never reads his real Pour folder
        // Clean up
        RowList cleanList; Label cleanSub; FlatBtn recycleBtn, scanBtn, selectBtn, namesBtn, cleanViewBtn; List<Suggestion> suggestions; bool scanning;
        // Left alone
        RowList leftList; Label leftSub; DateTime leftStamp;

        // the settings reached for most often, one page inside Manage
        void BuildEveryday()
        {
            var p = NewPage("Everyday", "Saving, names, the Gallery, osu! and the Shelf.", out _);
            kit = new PageKit(p, s, S(72));
            kits[p] = kit;
            curSec = "everyday";
            SavingRows();
            SmartRows();
            GalleryPlayerRows();
            OsuModeRows();
            kit.Section("Shelf");
            R("Shelf", "Park files from different folders, then drop them in one place.", kit.Button("Open the Shelf", () => ShelfStore.Show()));
            kit.Done();
            Slim(p);
            Ux.Dark(p);
        }

        void PageShown(int i)
        {
            if (i == PDownloads) DownloadsShown();
            else if (i == PFolders && (foldersDirty || Groups.Stamp() != groupsSeen)) RebuildFolders();
            else if (i == PGallery) { RefreshGallery(); if (!forTest) gallery.Focus(); }
            else if (i == PCleanup && suggestions == null) ScanCleanup();
            else if (i == PLeft) RefreshLeft(true);
            else if (i == PStats) RefreshStats();
            else if (i == PSetup) ShowSetupPage();
        }

        // called by the 2 s timer
        void TickPages(bool historyChanged)
        {
            if (page == PLeft) RefreshLeft(false);
            if (page == PFolders) LookAtGroups();
            if (historyChanged && page == PGallery) RefreshGallery();
            if (historyChanged && page == PStats) RefreshStats();
            if (historyChanged && page == PDownloads) ShowDownloads();   // "Sorted into …" under a finished download
        }

        static string FolderOf(string path) => Path.GetFileName(Path.GetDirectoryName(path) ?? "") ?? "";

        // ------------------------------------------------------------ Gallery
        void BuildGallery()
        {
            var p = NewPage("Gallery", "", out gallerySub);
            foreach (var (label, key) in new[] { ("Overview", "all"), (st.Name(Kind.Images), "images"), (st.Name(Kind.Logos), "logos"), (st.Name(Kind.PFPs), "pfps"), (st.Name(Kind.Videos), "videos"), (st.Name(Kind.Audio), "audio"), ("Downloads", "downloads"), ("Pour", "pour"), ("Starred", "starred"), (st.Name(Kind.Documents), "documents"), (st.Name(Kind.Archives), "archives"), (st.Name(Kind.Installers), "installers") })
                { var chip = AddPill(p, label, key); if (key == "pour") pourChip = chip; if (key == "starred") starChip = chip; }
            AddLinkedChips(p);   // 2.2.0: one chip for each linked folder
            AddRowEnds(p);
            chipRow = p;
            p.Resize += (o, e) => LayoutChips();
            p.VisibleChanged += (o, e) => { if (p.Visible) LayoutChips(); };   // resized while another page was on show
            gallery = new GalleryView(s) { Location = new Point(0, S(160)), Size = new Size(p.Width, p.Height - S(160)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            gallery.Open += GalleryClick;
            gallery.Menu += GalleryMenu;
            gallery.Recycle += RecycleImage;
            gallery.Edit += EditPicture;
            gallery.Hide += HideCard;
            p.Controls.Add(gallery);
            BuildGalleryTools(p);
            LayoutChips();
        }

        // ------------------------------------------------------------ 2.2.0: linked folders in the Gallery
        // A linked folder's files are shown where they are. The index keeps what is in each folder in memory and watches it;
        // it is made once for the window and lives through a zoom or theme rebuild.
        LinkedIndex linkIdx;
        LinkedIndex LinkIdx => linkIdx ?? (linkIdx = MakeLinkIndex());
        public LinkedIndex LinkedIndexForTest => LinkIdx;
        internal List<GalleryItem> GalleryItemsForTest(string filter) => GalleryItems(filter, PourDir());
        readonly List<FlatBtn> linkChips = new List<FlatBtn>();
        public IReadOnlyList<FlatBtn> LinkChipsForTest => linkChips;
        readonly object linkedGate = new object();
        int linkedDirty;
        bool foldersDirty;
        List<LinkedFolder> LinkedSnapshot() { lock (linkedGate) return st.Linked.ToList(); }
        LinkedIndex MakeLinkIndex()
        {
            var ix = new LinkedIndex(LinkedSnapshot, a =>
            {
                try
                {
                    if (IsDisposed) return;
                    if (System.Threading.Thread.CurrentThread.ManagedThreadId == uiThread) a();
                    else if (IsHandleCreated) BeginInvoke(a);
                    else System.Threading.Interlocked.Exchange(ref linkedDirty, 1);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            });
            ix.Changed += LinkedChanged;
            return ix;
        }
        void LinkedChanged()
        {
            if (IsDisposed) return;
            try
            {
                if (page == PGallery && (galleryFilter.StartsWith("link:") || galleryFilter == "downloads" || galleryFilter == "all")) RefreshGallery();
                if (page == PFolders) RebuildFolders();
                else foldersDirty = true;
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void AddLinkedChips(Control p)
        {
            foreach (var c in linkChips) { galleryChips.Remove(c); chipText.Remove(c); if (chipFont.TryGetValue(c, out var f)) { f.Dispose(); chipFont.Remove(c); } try { p.Controls.Remove(c); c.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }
            linkChips.Clear();
            foreach (var lf in LinkedFolders.Heads(st.Linked).Where(x => x.Gallery))
            {
                var chip = AddPill(p, lf.Label, lf.ChipKey);
                linkChips.Add(chip);
            }
        }

        // the list changed (a folder added, taken off, renamed, or one of its switches turned): the chips, the index and the page follow
        void LinkedFoldersChanged(bool save = true, bool rows = false)
        {
            lock (linkedGate) LinkedFolders.Follow(st.Linked, st.OrganiseIds);
            if (save) Save(false);
            if (chipRow != null) { AddLinkedChips(chipRow); LayoutChips(); }
            LinkIdx.RefreshAsync();
            if (page == PGallery) RefreshGallery();
            RebuildFolders();
        }

        // a folder to link: the picker, then the rules (once only), then it starts to be watched
        public string AddLinkedFolder(string path, bool announce = true)
        {
            string why = LinkedFolders.AddProblem(st.Linked, path);
            var have = LinkedFolders.Head(st.Linked, st.Linked.FirstOrDefault(x => Paths.Same(x.Path, path)));
            if (why != null && have != null && announce && !forTest)
            {
                using (var d = new DarkConfirm("Linked already", Paths.Full(path) + " is linked as " + have.Label + (have.Gallery && !st.HiddenPills.Contains(have.ChipKey) ? "." : ", and its pill is hidden."), "Show it", s))
                    if (d.ShowDialog(this) == DialogResult.OK) { ShowPage(PGallery); ShowFolderInGallery(path); }
                return why;
            }
            if (why != null) { if (announce && !forTest) DarkDialog.Tell(this, "Can't link that folder", why, s); return why; }
            var lf = new LinkedFolder { Id = LinkedFolder.NewId(), Path = Paths.Full(path), Audio = true, Other = true };   // a new link shows every kind
            lock (linkedGate) st.Linked.Add(lf);
            LinkedFoldersChanged(true, true);
            return null;
        }

        // one more folder in a section. One that is linked by itself already moves in with all it shows; its own pill goes. Null = done
        internal string AddToSection(LinkedFolder head, string path)
        {
            var have = st.Linked.FirstOrDefault(x => Paths.Same(x.Path, path));
            if (have == null)
            {
                string why = LinkedFolders.AddProblem(st.Linked, path);
                if (why != null) return why;
                lock (linkedGate) st.Linked.Add(new LinkedFolder { Id = LinkedFolder.NewId(), Path = Paths.Full(path), In = head.Id });
            }
            else
            {
                var its = LinkedFolders.Head(st.Linked, have);
                if (ReferenceEquals(its, head)) return "That folder is in " + head.Label + " already.";
                lock (linkedGate)
                    foreach (var f in ReferenceEquals(its, have) ? LinkedFolders.Section(st.Linked, have) : new List<LinkedFolder> { have }) f.In = head.Id;
                st.HiddenPills.Remove(have.ChipKey);
            }
            LinkedFoldersChanged(true, true);
            return null;
        }

        void AddToSectionAsk(LinkedFolder head)
        {
            string f = FolderPicker.Pick(this, "Another folder for " + head.Label, null);
            if (string.IsNullOrEmpty(f)) return;
            string why = AddToSection(head, f);
            if (why != null) { DarkDialog.Tell(this, "Can't add that folder", why, s); return; }
            if (page == PGallery) PickPill(head.ChipKey);
            Say(head.Label + " shows " + Path.GetFileName(Paths.Full(f)) + " too.");
        }

        // one folder out of a section; when it is the first, the next one takes its place and the section keeps its name and pill
        internal void TakeFromSection(LinkedFolder f)
        {
            var all = LinkedFolders.Section(st.Linked, LinkedFolders.Head(st.Linked, f));
            if (all.Count < 2) { RemoveLinkedFolder(f); return; }
            var gone = f;
            lock (linkedGate)
            {
                if (ReferenceEquals(all[0], f)) { gone = all[1]; if (f.Name.Length == 0) f.Name = LinkedFolder.Clean(f.Label); f.Path = gone.Path; folderAt.Remove(f.Id); }
                st.Linked.Remove(gone); st.OrganiseIds.Remove(gone.Id);
            }
            LinkedFoldersChanged(true, true);
        }

        void PickLinkedFolder()
        {
            string f = FolderPicker.Pick(this, "Link a folder to the Gallery", null);
            if (string.IsNullOrEmpty(f) || LinkAround(f)) return;
            AddLinkedFolder(f);
        }

        public void RemoveLinkedFolder(LinkedFolder lf)
        {
            if (!st.Linked.Contains(lf)) return;
            lock (linkedGate)
                foreach (var f in LinkedFolders.Section(st.Linked, lf)) { st.Linked.Remove(f); st.OrganiseIds.Remove(f.Id); }
            st.HiddenPills.Remove(lf.ChipKey);
            LinkedFoldersChanged(true, true);   // the index drops its watcher; the folder and its files are not touched
        }

        public void GalleryFilterForTest(string f) { galleryFilter = f; RefreshGallery(); }
        internal Font[] ChipFontsForTest => galleryChips.Select(c => c.Font).ToArray();

        // Pour's download folder, if it exists (the Pour chip only shows then)
        string PourDir()
        {
            string d = forTest ? PourFolderForTest : Engine.PourFolder();
            try { return !string.IsNullOrEmpty(d) && Directory.Exists(d) ? d : null; } catch { return null; }
        }

        // a click: videos and songs open in his default player (Settings > Open media in default player), or play right here when that's off; images open in his photo app
        public string GalleryRouteForTest;   // tests: what the last Gallery click did (player, default, folder, open, look)
        public void GalleryOpenForTest(string path) => GalleryOpen(path);
        public void GalleryClickForTest(string path) => GalleryClick(path);
        // the left click: quick look for what it can show; Enter (GalleryOpen) still opens the normal app
        void GalleryClick(string path)
        {
            if (PileKey(path) is string pile) { PickPill(pile); return; }
            bool kept = GalleryItem.IsProgram(path);
            var item = !kept && QuickLookView.CanShow(path) ? gallery.Shown.FirstOrDefault(x => !x.Folder && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)) : null;
            if (item == null) { GalleryOpen(path); return; }
            if (forTest) GalleryRouteForTest = "look";
            if (!forTest || LookOpensForTest) Look(new List<GalleryItem> { item });
        }
        void GalleryOpen(string path)
        {
            if (PileKey(path) is string pile) { PickPill(pile); return; }
            if (FolderModeOf() != null && Directory.Exists(path)) { GoFolder(path); return; }
            if (Directory.Exists(path)) { OpenFolderHere(path); return; }
            bool media = GalleryItem.IsPlayable(path);
            string route = media ? (st.ExtPlayer ? "default" : "player") : GalleryItem.IsProgram(path) ? "folder" : "open";
            if (forTest) { GalleryRouteForTest = route; return; }
            if (route == "player") PlayVideo(path);
            else if (route == "folder") ShowInFolder(path);   // a click never starts an installer
            else OpenPath(path);   // his default app for it (the default player for videos and songs)
        }

        void PlayVideo(string path)
        {
            if (forTest && !LookOpensForTest) return;
            if (!File.Exists(path)) { RefreshGallery(); return; }
            ClosePlayer(); CloseLook(false);
            player = new VideoPlayer(path, s) { Bounds = Body, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            player.Closed += () => BeginInvoke((Action)ClosePlayer);
            player.OpenOutside += OpenPath;
            if (QuickLookView.MayEdit(path)) player.EditAsked += p => BeginInvoke((Action)(() => { try { EditPlaying(p); } catch (Exception ex) { Log.Crash(ex); } }));
            Controls.Add(player); Invalidate();
            player.BringToFront();
            player.Start();
        }

        // the player lets go of the file here, so Move / Recycle work straight after
        void ClosePlayer()
        {
            var p = player; player = null;
            if (p == null) return;
            p.Stop();
            Controls.Remove(p); Invalidate();
            p.Dispose();
            gallery?.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            int zoom = ZoomKey(keyData);
            if (zoom != 0) { try { KeyZoom(keyData, zoom); } catch (Exception ex) { Log.Crash(ex); } return true; }
            try { if (TrailKey(keyData)) return true; } catch (Exception ex) { Log.Crash(ex); return true; }
            try { if (PageKey(keyData)) return true; } catch (Exception ex) { Log.Crash(ex); return true; }
            if (look != null && (keyData & Keys.Alt) == 0)
            {
                bool taken = true;
                try { taken = look.HandleKey(keyData, ((long)msg.LParam & 0x40000000) != 0); } catch (Exception ex) { Log.Crash(ex); }
                if (!taken) return false;   // for the box being typed in
                return true;   // nothing reaches the page behind it
            }
            // on the Downloads page a link can be pasted without clicking the box first
            if (keyData == (Keys.Control | Keys.V) && player == null && page == PDownloads && !Typing && PasteLinks()) return true;
            if (player != null)
            {
                try { if (player.HandleKey(keyData)) return true; } catch (Exception ex) { Log.Crash(ex); }
                if ((keyData & Keys.Control) != 0) return true;   // no page switching behind the player
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // an open picture takes the zoom keys; behind the player nothing does; else it is the app's text size
        void KeyZoom(Keys keyData, int zoom)
        {
            if (look != null) look.HandleKey(keyData, false);
            else if (player != null) return;
            else if (zoom == 2) SetZoom(100);
            else StepZoom(zoom);
        }
        public bool KeyZoomForTest(Keys k) { int z = ZoomKey(k); if (z != 0) KeyZoom(k, z); return z != 0; }

        // Ctrl + wheel by what is under the mouse: the open picture, the Gallery's cards, or else the app's text size
        int zoomAcc;
        void CtrlWheel(Control under, Point screen, int delta)
        {
            if (look != null) { zoomAcc = 0; look.CtrlWheel(screen, delta); return; }
            if (player != null) return;
            if (under != null && under == gallery && gallery.View == RowView.Icons) { zoomAcc = 0; SizeByWheel(delta); return; }
            zoomAcc += delta;
            while (zoomAcc >= 120) { zoomAcc -= 120; StepZoom(+1); }
            while (zoomAcc <= -120) { zoomAcc += 120; StepZoom(-1); }
        }
        public void CtrlWheelForTest(Control under, int delta) => CtrlWheel(under, under == null ? Point.Empty : under.PointToScreen(new Point(under.Width / 2, under.Height / 2)), delta);

        // Ctrl + / Ctrl = / Ctrl - (main row or number pad): +1 / -1; Ctrl + 0: 2 (back to 100%); anything else 0
        public static int ZoomKey(Keys keyData)
        {
            var mods = keyData & Keys.Modifiers;
            if ((mods & Keys.Control) == 0 || (mods & Keys.Alt) != 0) return 0;
            bool shift = (mods & Keys.Shift) != 0;
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Oemplus: case Keys.Add: return 1;          // Ctrl + = and Ctrl + Shift + = (the + key)
                case Keys.OemMinus: case Keys.Subtract: return -1;
                case Keys.D0: case Keys.NumPad0: return shift ? 0 : 2;
                default: return 0;
            }
        }

        // Ctrl + mouse wheel anywhere in this window (the wheel goes to whichever control is under the mouse)
        sealed class ZoomWheel : IMessageFilter
        {
            readonly MainWindow w;
            public ZoomWheel(MainWindow window) { w = window; }
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != 0x020A) return false;   // WM_MOUSEWHEEL
                long wp = m.WParam.ToInt64();
                if (w.IsDisposed || !w.IsHandleCreated || !w.Owns(m.HWnd)) return false;
                if ((wp & 0x0008) == 0)   // MK_CONTROL
                {
                    try { return w.WheelToPage(m.HWnd, (short)((wp >> 16) & 0xFFFF)); }
                    catch (Exception ex) { Log.Crash(ex); return false; }
                }
                long lp = m.LParam.ToInt64();
                try { w.CtrlWheel(Control.FromChildHandle(m.HWnd), new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)), (short)((wp >> 16) & 0xFFFF)); }
                catch (Exception ex) { Log.Crash(ex); }
                return true;
            }
        }
        ZoomWheel zoomWheel;

        bool Owns(IntPtr h)
        {
            var c = Control.FromChildHandle(h);
            return c != null && c.FindForm() == this;
        }

        // The wheel over the side menu, a title or a gap: nothing there scrolls, so the page in view takes it (its own bar, or
        // the list that fills it). false = what is under the mouse deals with it itself
        bool WheelToPage(IntPtr h, int delta)
        {
            for (var c = Control.FromChildHandle(h); c != null && c != this; c = c.Parent)
            {
                if (c is OverlayScroll bar) { if (bar.CanWheel) return false; }
                else if (c is RowList list) { if (list.CanWheel) return false; }
                else if (c is Panel p && bars.TryGetValue(p, out var own)) { if (own.CanWheel) return false; }
                else if (c is TextBoxBase t ? t.Multiline : TakesWheel(c.GetType())) return false;
            }
            foreach (var kv in bars)
                if (kv.Key.Visible && kv.Value.CanWheel) { kv.Value.Wheel(delta); return true; }
            var fills = Inside(PageNow).Where(c => c.Visible && (c is GalleryView || c is RowList l && l.CanWheel)).OrderByDescending(c => c.Width * c.Height).FirstOrDefault();
            if (fills is RowList r) { r.WheelFrom(delta); return true; }
            if (fills is GalleryView g) { g.WheelFrom(delta); return true; }
            return false;
        }

        static IEnumerable<Control> Inside(Control c) => c == null ? Enumerable.Empty<Control>() : c.Controls.Cast<Control>().SelectMany(k => new[] { k }.Concat(Inside(k)));

        // a control of ours with a wheel of its own (the volume, quick look)
        static readonly Dictionary<Type, bool> takesWheel = new Dictionary<Type, bool>();
        static bool TakesWheel(Type t)
        {
            if (!takesWheel.TryGetValue(t, out bool yes))
                takesWheel[t] = yes = t.GetMethod("OnMouseWheel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(MouseEventArgs) }, null)?.DeclaringType.Assembly == typeof(MainWindow).Assembly;
            return yes;
        }

        void HookZoomWheel()
        {
            if (zoomWheel == null && !forTest) { zoomWheel = new ZoomWheel(this); Application.AddMessageFilter(zoomWheel); sides = new SideButtons(this); Application.AddMessageFilter(sides); }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            KeepSize();
            if (zoomWheel != null) { Application.RemoveMessageFilter(zoomWheel); zoomWheel = null; Application.RemoveMessageFilter(sides); sides = null; }
            base.OnHandleDestroyed(e);
        }

        void GalleryMenu(GalleryItem it)
        {
            var m = BuildGalleryMenu(it);
            if (m != null) m.Pop();
        }

        // the menu for a card, the picked cards or the empty space (tests read it without showing it)
        public ToolStripDropDown GalleryMenuForTest(GalleryItem it) => BuildGalleryMenu(it);
        ToolStripDropDown BuildGalleryMenu(GalleryItem it)
        {
            if (it?.Pile != null) return galleryChips.FirstOrDefault(c => KeyOf(c) == it.Pile) is FlatBtn its ? PileMenu(it.Pile, its) : null;
            var more = GalleryMenuMore(it);
            if (more != null) return more;
            string path = it.Path;
            if (it.Gone && it.Key.Length > 0)
            {
                var gone = Menus.Make(s);
                gone.Head(Path.GetFileName(path), s);
                gone.Item("Hide from Gallery", () => HideCard(it), s, true);
                return gone;
            }
            if (it.Gone)   // a starred file that is missing: all there is to do is take the star off
            {
                var missing = Menus.Make(s);
                missing.Head(Path.GetFileName(path), s);
                missing.StarItem(new[] { path }, s, RefreshGallery);
                return missing;
            }
            if (!File.Exists(path)) { RefreshGallery(); return null; }
            string here = Path.GetDirectoryName(path);
            var one = new List<string> { path };
            var menu = Menus.Make(s);
            menu.Head(Path.GetFileName(path), s);
            IconsFor(menu, one,
                open: it.Video ? () => PlayVideo(path) : (Action)(() => OpenPath(path)),   // his default app for it
                copy: it.Video || it.Doc ? () => CopyFile(path) : (Action)(() => CopyImage(path)),
                cut: () => Cut(one), rename: () => GalleryRename(path), openName: it.Video ? "Play" : FileMenu.OpenName);
            menu.Item("Show in folder", () => ShowInFolder(path), s);
            LookItems(menu, path, () => { gallery.Pick(path); GalleryAct("look"); });
            if (Unpack.IsArchive(path)) menu.Item("What's inside…", () => ZipBox(path), s);
            ConvertToSub(menu, one);
            if (!it.Pour && !it.Dl && !it.Linked)   // Pour's folder and linked folders are browse only: Refill never sorts out of them
            {
                var places = new List<(string, Action)>();
                foreach (var k in it.Doc ? new Kind[0] : it.Audio ? new[] { Kind.Audio } : it.Video ? new[] { Kind.Videos } : new[] { Kind.Images, Kind.Logos, Kind.PFPs })
                {
                    if (Paths.Same(st.TargetDir(k), here)) continue;
                    var to = k;
                    places.Add((st.Name(k), () => MoveImage(path, to, null)));
                }
                var move = menu.Sub("Move to", s).DropDown;
                foreach (var (name, run) in places) move.Item(name, run, s);
                move.Item("Another folder…", () =>
                {
                    string f = FolderPicker.Pick(this, "Move " + Path.GetFileName(path) + " to", here);
                    if (f == null || Paths.Same(f, here)) return;
                    if (engine.Protected.Any(pr => Paths.Under(f, pr))) { DarkDialog.Tell(this, "Can't move it there", "Refill never touches " + Short(f) + ".", s); return; }
                    MoveImage(path, it.Kind, f);
                }, s);
            }
            else if (it.Linked) MoveSub(menu, one, new List<(string, Action)>());
            menu.StarItem(one, s);
            menu.SendToPhone(one, s);
            var rest = menu.Sub("More", s).DropDown;
            rest.Item("Copy path", () => CopyText(path), s);
            TagSub(rest, one);
            rest.Item("Put on the Shelf", () => ShelveFiles(one), s);
            if (it.Video) rest.Item(it.Audio ? "Song info" : "Video info", () => VideoInfoBox(it), s);
            else if (!it.Doc) rest.Item("Image info", () => ImageInfoBox(path), s);
            if (it.Key.Length > 0) rest.Item("Hide from Gallery", () => HideCard(it), s);
            return menu;
        }

        // Hide on a Downloads card: the card goes (Settings > Downloads can show it again), the file is never touched
        public void HideCardForTest(GalleryItem it) => HideCard(it);
        void HideCard(GalleryItem it)
        {
            if (it == null || it.Key.Length == 0) return;
            DlHistory.Hide(it.Key, Path.GetFileName(it.Path), it.Path, LandedFileForTest);
            RefreshGallery();
            UpdateHiddenCards();
        }

        // a video goes on the clipboard as the file itself (pastes into Discord and Explorer)
        void CopyFile(string path)
        {
            try
            {
                var data = new DataObject();
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
                Clipboard.SetDataObject(data, true);
            }
            catch (Exception ex) { Log.Crash(ex); DarkDialog.Tell(this, "Couldn't copy it", ex.Message, s); }
        }

        void VideoInfoBox(GalleryItem it)
        {
            var fi = new FileInfo(it.Path);
            if (!fi.Exists) return;
            string site = Zone.Site(it.Path);
            DarkDialog.Tell(this, fi.Name,
                Cleanup.Size(fi.Length) + " · " + fi.Extension.TrimStart('.').ToUpperInvariant() + (it.Audio ? " audio\n" : " video\n") +
                "Changed " + fi.LastWriteTime.ToString("d MMM yyyy, HH:mm") + (it.Pour ? "\nDownloaded with Pour" : "") + (string.IsNullOrEmpty(site) ? "" : "\nFrom " + site) + "\n\n" + fi.FullName, s);
        }

        // Copy: the picture itself (PNG keeps transparency) plus the file, so Discord and Paint both paste it
        void CopyImage(string path)
        {
            try
            {
                var data = new DataObject();
                data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
                Bitmap bmp = null;
                try { using (var fs = File.OpenRead(path)) using (var img = Image.FromStream(fs)) bmp = new Bitmap(img); }
                catch { bmp = ImageProbe.Thumb(path, 4096); }   // webp and friends: Windows' own decoder
                if (bmp != null)
                {
                    data.SetImage(bmp);
                    var png = new MemoryStream();
                    bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                    data.SetData("PNG", false, png);
                }
                Clipboard.SetDataObject(data, true);
                bmp?.Dispose();   // the clipboard has its own copy now
            }
            catch (Exception ex) { Log.Crash(ex); DarkDialog.Tell(this, "Couldn't copy it", ex.Message, s); }
        }

        // a move he chose: recorded in History like any other, so Undo puts it back
        void MoveImage(string path, Kind to, string intoDir)
        {
            // to another drive it is a real copy: with progress, Pause and Cancel (MainWindow.Organise.cs)
            if (intoDir != null && !Mover.SameVolume(path, intoDir)) { FileJob("Moving " + Path.GetFileName(path), c => Ops.Move(new[] { path }, intoDir, c)); return; }
            Work(() =>
            {
                var d = new Decision { Verdict = Verdict.Move, Kind = to, Why = "you moved it here", Site = Zone.Site(path) };
                var r = engine.Sort(path, d, "", intoDir);
                return r != null && r.State == MoveState.Done ? null : "Refill couldn't move it" + (r?.Error != null ? ": " + r.Error : ".");
            }, err => { if (err != null) DarkDialog.Tell(this, "Couldn't move it", err, s); RefreshGallery(); });
        }

        void ImageInfoBox(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return;
            var info = ImageProbe.Read(path);
            string dims = info != null && info.Width > 0 ? info.Width + " × " + info.Height + (info.Transparent ? ", transparent" : "") : "unknown size";
            string site = Zone.Site(path);
            DarkDialog.Tell(this, fi.Name,
                dims + "\n" + Cleanup.Size(fi.Length) + " · " + fi.Extension.TrimStart('.').ToUpperInvariant() + "\n" +
                "Changed " + fi.LastWriteTime.ToString("d MMM yyyy, HH:mm") + (string.IsNullOrEmpty(site) ? "" : "\nFrom " + site) + "\n\n" + fi.FullName, s);
        }

        // the bin button on a card: the same Delete as the menu (a question, the Recycle Bin, Undo)
        void RecycleImage(string path)
        {
            if (!File.Exists(path)) { RefreshGallery(); return; }
            DeleteFilesAsk(new[] { path });
        }

        string pickedIn;   // the section the selection was made in
        void RefreshGallery()
        {
            if (!SetUp) return;
            string pour = PourDir();
            if (pourShown != (pour != null)) { pourShown = pour != null; LayoutChips(); }
            if (galleryFilter == "pour" && !pourShown) galleryFilter = "all";
            if (starShown != Stars.Now.Count > 0) { starShown = !starShown; LayoutChips(); }
            if (Visiting && !Directory.Exists(Opened().Path)) galleryFilter = "starred";   // it was deleted, or its drive pulled out
            if (galleryFilter == "starred" && !starShown) galleryFilter = "all";
            if (galleryFilter.StartsWith("link:") && !linkChips.Any(c => (c.Tag as string) == galleryFilter)) galleryFilter = "all";   // that folder was taken off the list
            if (pickedIn != galleryFilter) { if (pickedIn != null) gallery.DropPicks(); pickedIn = galleryFilter; }   // what is picked stays behind in its section
            LayoutChips();   // the arrow takes the name of what it is showing
            MarkPills();
            ShowGalleryView();

            if (gallery.ContainsFocus == false && ActiveControl is FlatBtn chipOn && galleryChips.Contains(chipOn) && !forTest) gallery.Focus();
            if (ShowFolderView()) return;
            if (galleryFilter == "all") { ShowOverview(pour); return; }
            var list = TagKeep(GalleryItems(galleryFilter, pour)).ToList();
            foreach (var i in list) i.Section = "";
            gallery.SetItems(list, galleryFilter == "starred" ? GalleryFlow.None : GalleryFlow.Section);   // Starred keeps its own order
            int songs = list.Count(i => i.Audio), videos = list.Count(i => i.Video) - songs, files = list.Count(i => i.Doc), images = list.Count - videos - songs - files;
            string Many(int n, string one, string many) => n > 0 ? n + " " + (n == 1 ? one : many) : null;
            string counts = string.Join(", ", new[] { Many(images, "image", "images"), Many(videos, "video", "videos"), Many(songs, "song", "songs"), Many(files, files == list.Count ? "file" : "other file", files == list.Count ? "files" : "other files") }.Where(x => x != null));
            string Places(LinkedFolder l) => LinkedFolders.Section(st.Linked, l) is var all && all.Count > 1 ? all.Count + " folders" : Short(l.Path);
            var linkedNow = galleryFilter.StartsWith("link:") ? st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter) : null;
            gallery.Empty = linkedNow != null ? (LinkedFolders.Section(st.Linked, linkedNow).Any(f => !LinkIdx.Known(f.Id)) ? "Looking in " + linkedNow.Label + "…" : LinkedFolders.Section(st.Linked, linkedNow).All(f => LinkIdx.StateOf(f.Id) == LinkedIndex.State.Missing) ? LinkedFolders.WhyMissing(linkedNow.Path) : "Nothing to show in " + linkedNow.Label + " yet.") : galleryFilter == "downloads" ? "Nothing downloaded yet." : galleryFilter == "pour" ? "Nothing in Pour's folder yet." : galleryFilter == "starred" ? "Nothing starred." : galleryFilter == "videos" ? "No videos sorted yet." : galleryFilter == "audio" ? "No audio sorted yet." : "Nothing sorted here yet.";
            gallerySub.Text = linkedNow != null
                ? (list.Count == 0 ? "Files in " + Places(linkedNow) + " show up here where they are. Refill won't sort them." : counts + " · in " + Places(linkedNow) + " · click to " + (images + files == 0 ? "play" : videos + songs == 0 ? "look" : "look or play") + ", right-click for more")
                : galleryFilter == "starred"
                ? list.Count + " starred · click to open, right-click to unstar"
                : list.Count == 0
                ? (galleryFilter == "downloads" ? (st.DlHistory ? "Every file that lands in Downloads, from any app, shows up here, whatever its type." : "Every file you download on the Downloads page shows up here, whatever its type.") : galleryFilter == "pour" ? "Videos and songs you download with Pour show up here (" + Short(pour) + ")." : "Images, logos, PFPs, videos and audio Refill sorted show up here.")
                : galleryFilter == "downloads" ? list.Count + (list.Count == 1 ? " file" : " files") + " you downloaded · click to look" + (videos + songs > 0 ? " or play" : "") + ", right-click for more, drag into a folder or a chat"
                : counts + " · click to " + (images + files == 0 ? "play" : videos + songs == 0 ? "look" : "look or play") + ", right-click for more, drag into Discord";
        }

        // what the Gallery shows for a chip: newest first
        internal List<GalleryItem> GalleryItems(string filter, string pourDir)
        {
            var items = new List<GalleryItem>();
            // every file under dir, one folder at a time: a subfolder he can't read is skipped instead of ending the list
            // (AllDirectories stops at the first one). Links / junctions aren't followed, so a loop can't hang it.
            List<FileInfo> FilesUnder(string top)
            {
                var found = new List<FileInfo>();
                var todo = new Stack<DirectoryInfo>();
                todo.Push(new DirectoryInfo(top));
                while (todo.Count > 0)
                {
                    var d = todo.Pop();
                    try { found.AddRange(d.EnumerateFiles()); } catch (Exception ex) { Log.Write("gallery: can't read " + d.FullName + ": " + ex.Message); continue; }
                    try { foreach (var sub in d.EnumerateDirectories()) if (!FileOps.IsLink(sub) && !Incoming.Holds(sub.FullName)) todo.Push(sub); } catch (Exception hid) { Log.Hidden(hid); }
                }
                return found;
            }
            void Scan(string dir, Kind k, bool video, bool pour, bool audio = false)
            {
                try
                {
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                    // Pour keeps playlists and "Singles" in subfolders; Refill's own type folders are flat
                    var files = pour ? FilesUnder(dir) : new DirectoryInfo(dir).EnumerateFiles().Concat(SmartRule.YearFolders(dir, st.SmartRules).SelectMany(FilesUnder));
                    foreach (var f in files)
                    {
                        if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || Classifier.IsPartial(f.Name)) continue;
                        bool isVideo = (video || !audio) && Classifier.VideoExt.Contains(f.Extension), isAudio = audio && Classifier.AudioExt.Contains(f.Extension);
                        // the editor saves beside the original, so a GIF can sit with the videos and a video with the pictures: both show
                        bool ok = video || audio ? isVideo || isAudio || video && !pour && f.Extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) : isVideo || Classifier.ImageExt.Contains(f.Extension) || Classifier.LogoExt.Contains(f.Extension);
                        if (ok) items.Add(new GalleryItem { Path = f.FullName, Kind = isAudio ? Kind.Audio : k, Video = isVideo || isAudio, Audio = isAudio, Pour = pour, Size = f.Length, When = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc });
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
            bool all = filter == "all";
            if (all || filter == "images") Scan(st.TargetDir(Kind.Images), Kind.Images, false, false);
            if (all || filter == "logos") Scan(st.TargetDir(Kind.Logos), Kind.Logos, false, false);
            if (all || filter == "pfps") Scan(st.TargetDir(Kind.PFPs), Kind.PFPs, false, false);
            if (all || filter == "videos") Scan(st.TargetDir(Kind.Videos), Kind.Videos, true, false);
            if (all || filter == "audio") Scan(st.TargetDir(Kind.Audio), Kind.Audio, false, false, true);
            void Files(Kind k)
            {
                string dir = st.TargetDir(k);
                try
                {
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles().Concat(SmartRule.YearFolders(dir, st.SmartRules).SelectMany(FilesUnder)))
                        if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !Classifier.IsPartial(f.Name) && Classifier.ByExtension(f.Name) == k)
                            items.Add(new GalleryItem { Path = f.FullName, Kind = k, Doc = true, Size = f.Length, When = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc });
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
            foreach (var k in FileKinds) if (all || filter == k.key) Files(k.kind);
            if (filter == "pour") Scan(pourDir, Kind.Videos, true, true, true);   // Pour's videos and its mp3s
            if (filter == "downloads") { Downloaded(items, FilesUnder); items.AddRange(LinkIdx.HistoryCards()); }   // a linked folder that asked to be on this chip
            if (filter == "starred") return Starred();   // in the order they were starred, newest star first
            if (filter.StartsWith("link:")) { var head = st.Linked.FirstOrDefault(x => x.ChipKey == filter); if (head != null) items.AddRange(LinkIdx.Cards(LinkedFolders.Section(st.Linked, head))); }
            return items.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderByDescending(i => i.When).Take(filter == "downloads" || filter == "pour" ? 600 : 5000).ToList();
        }

        // the Starred chip: what is starred, where it is. A deleted one isn't shown (the side menu still has it); one on a drive that isn't plugged in is, greyed
        List<GalleryItem> Starred()
        {
            var items = new List<GalleryItem>();
            foreach (var path in Stars.All())
            {
                bool dir = Directory.Exists(path), file = !dir && File.Exists(path);
                if (!dir && !file && Gone.Missing(path)) continue;
                bool pic = file && GalleryItem.IsPicture(path), vid = file && GalleryItem.IsVideo(path), aud = file && GalleryItem.IsAudio(path);
                var it = new GalleryItem
                {
                    Path = path, Folder = dir, Kind = dir ? Kind.Folders : Classifier.ByExtension(path) ?? Kind.Other, Video = vid || aud, Audio = aud,
                    Doc = !dir && !pic && !vid && !aud, Linked = st.Linked.Any(x => Paths.Under(path, x.Path)), Gone = !dir && !file, Status = dir || file ? "" : "Missing",
                };
                try
                {
                    if (file) { var f = new FileInfo(path); it.Size = f.Length; it.When = f.LastWriteTimeUtc; }
                    else if (dir) { it.When = Directory.GetLastWriteTimeUtc(path); it.Peek = new List<string>(); it.Count = Directory.EnumerateFileSystemEntries(path).Take(1000).Count(); }
                }
                catch (Exception hid) { Log.Hidden(hid); it.Count = -1; }
                items.Add(it);
            }
            return items;
        }

        // the Downloads chip: every finished download, any type, wherever the sorter has put it since.
        // A torrent's or gallery's folder shows each file in it, and so does the folder a zip was unpacked into.
        void Downloaded(List<GalleryItem> items, Func<string, List<FileInfo>> filesUnder)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var landed = DlHistory.Load(LandedFileForTest);
            var hidden = new HashSet<string>(landed.Where(x => x.Hidden).Select(x => x.Key));
            void Add(string path, DlItem it, string from, DateTime when, long size)
            {
                if (!seen.Add(path)) return;
                if (it != null && hidden.Contains("dl:" + it.Id)) return;   // hidden: no card, and no history card for the same file either
                bool pic = GalleryItem.IsPicture(path), vid = GalleryItem.IsVideo(path), aud = GalleryItem.IsAudio(path);
                if (!pic && !vid && !aud && RowThumbs.KindOf(path) == "picture") pic = true;   // a picture whose ending is missing: its bytes say so
                items.Add(new GalleryItem
                {
                    Path = path, Kind = Classifier.ByExtension(path) ?? Kind.Other, Video = vid || aud, Audio = aud, Doc = !pic && !vid && !aud,
                    Dl = true, Size = size, From = from, When = when,
                    Key = it != null ? "dl:" + it.Id : "",
                    Status = it != null && from.Length == 0 && it.Path.Length > 0 && !Paths.Same(Path.GetDirectoryName(it.Path), Path.GetDirectoryName(path)) ? "Moved to " + Path.GetFileName(Path.GetDirectoryName(path)) : "",
                });
            }
            void Folder(string dir, DlItem it, DateTime when)
            {
                int n = 0;
                foreach (var f in filesUnder(dir).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
                {
                    if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || Classifier.IsPartial(f.Name) || f.Name.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase)) continue;
                    Add(f.FullName, it, Path.GetFileName(dir.TrimEnd('\\', '/')), when.AddTicks(-n), f.Length);   // keeps the folder's files together, in name order
                    if (++n >= 400) break;
                }
            }
            try
            {
                var list = GalleryDownloadsForTest ?? (DownloadsForTest ? new List<DlItem>() : DlStore.Load());
                foreach (var it in list.Where(x => x.State == "done").OrderByDescending(x => x.Finished))
                {
                    var when = it.Finished == DateTime.MinValue ? it.Added : it.Finished;
                    string p = WhereNow(it.Path, when.AddMinutes(-1));
                    if (p.Length == 0 || DlHistory.InBin(p)) continue;
                    if (File.Exists(p)) { long len = 0; try { len = new FileInfo(p).Length; } catch (Exception hid) { Log.Hidden(hid); } Add(p, it, "", when, len); }
                    else if (Directory.Exists(p)) Folder(p, it, when);
                    if ((it.Unzip == "done" || it.Unzip == "recycled") && it.Path.Length > 0)   // the folder it was unpacked into, named after the archive
                    {
                        string un = WhereNow(Path.Combine(Path.GetDirectoryName(it.Path) ?? "", Path.GetFileNameWithoutExtension(it.Path)), when.AddMinutes(-1));
                        if (Directory.Exists(un)) Folder(un, it, when.AddTicks(-500));
                    }
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            if (st.DlHistory) Landed(items, seen);
        }

        public string LandedFileForTest;   // tests: their own landed.jsonl

        // Settings > Downloads > "Downloads history in the Gallery": every file that landed in Downloads from any app.
        // Each card follows its file (by its NTFS id, then by Refill's own moves); a file that's gone has no card, only its record.
        void Landed(List<GalleryItem> items, HashSet<string> seen)
        {
            try
            {
                var shown = DlHistory.Update(l =>
                {
                    bool changed = false;
                    var top = l.Where(x => !x.Hidden && !x.Key.StartsWith("dl:")).OrderByDescending(x => x.When).Take(1500).ToList();
                    int here = 0;
                    for (int i = 0; i < top.Count; i++)
                    {
                        changed |= DlHistory.Follow(top[i], (p, since) => WhereNow(p, since));
                        if (!top[i].Gone && ++here == 600) { top.RemoveRange(i + 1, top.Count - i - 1); break; }
                    }
                    top.RemoveAll(x => x.Gone);   // the Gallery shows only what exists; its record stays, so Undo brings the card back
                    return (changed, top.Select(f => (f.Path, f.Key, f.Size, f.When, f.Gone, Status: DlHistory.Status(f))).ToList());
                }, LandedFileForTest);
                foreach (var f in shown)
                {
                    if (!seen.Add(f.Path)) continue;   // a Refill download's own card already shows it
                    bool pic = !f.Gone && GalleryItem.IsPicture(f.Path), vid = !f.Gone && GalleryItem.IsVideo(f.Path), aud = !f.Gone && GalleryItem.IsAudio(f.Path);
                    long size = f.Size; if (!f.Gone) try { size = new FileInfo(f.Path).Length; } catch (Exception hid) { Log.Hidden(hid); }
                    items.Add(new GalleryItem
                    {
                        Path = f.Path, Kind = Classifier.ByExtension(f.Path) ?? Kind.Other, Video = vid || aud, Audio = aud, Doc = !pic && !vid && !aud,
                        Dl = true, Size = size, When = f.When, Key = f.Key, Status = f.Status, Gone = f.Gone,
                    });
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ Clean up
        void BuildCleanup()
        {
            var p = NewPage("Clean up", "Suggestions for the Recycle Bin. Nothing goes until you click Recycle.", out cleanSub);
            recycleBtn = Btn(p, "Recycle selected", p.Width - S(200), 0, S(200), RecycleSelected, true);
            OnTitle(recycleBtn);
            selectBtn = Btn(p, "Select all", 0, S(72), S(130), SelectAllToggle);
            scanBtn = Btn(p, "Look again", S(138), S(72), S(130), ScanCleanup);
            namesBtn = Btn(p, "Old exports…", S(276), S(72), S(130), EditExports);
            cleanList = new RowList(s) { Location = new Point(0, S(116)), Size = new Size(p.Width, p.Height - S(116)), Empty = "Looking…" };
            cleanList.Checked += UpdateRecycleBtn;
            cleanList.Act += (it, act) => { if (act == "show" && it.Tag is Suggestion sg) ShowInFolder(sg.Path); else if (act == "open" && it.Tag is Suggestion so) OpenPath(so.Path); else if (act == "off" && it.Tag is Suggestion sf) TakeOffCleanup(new List<Suggestion> { sf }); };
            cleanList.Menu += (it, pt) => CleanMenu(it);
            cleanList.FileKeys += ListFileKeys;
            p.Controls.Add(cleanList);
            cleanViewBtn = ViewBtn(p, cleanList, "cleanup", p.Width - S(166), S(72), false);
            UpdateExportsLbl();
            cleanTitle = p.Controls[0];
            p.Resize += (o, e) => LayoutCleanHeader();
            LayoutCleanHeader();
        }

        Control cleanTitle;

        // Recycle (the one bright button) at the column's right edge beside the title; the quiet ones in a row under it
        void LayoutCleanHeader()
        {
            if (cleanTitle == null || recycleBtn == null) return;
            var p = recycleBtn.Parent;
            int right = Math.Min(p.ClientSize.Width, ColumnWidth + S(14)) - S(14);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int snug = Ux.Wide(recycleBtn.Text, recycleBtn.Font, flags) + S(32);
            int w = Math.Max(Math.Min(S(200), right - cleanTitle.Right - S(16)), snug);
            recycleBtn.SetBounds(right - w + recycleBtn.Inset, recycleBtn.Top, w, recycleBtn.Height);
            // the row under the title: View at the right edge, the three at the left give up width in a narrow window
            int viewW = cleanViewBtn.Width, each = Math.Max(S(40), Math.Min(S(130), (right - viewW - 3 * S(8)) / 3)), x = 0;
            foreach (var b in new[] { selectBtn, scanBtn, namesBtn }) { b.SetBounds(x, b.Top, each, b.Height); x += each + S(8); }
            cleanViewBtn.SetBounds(right - viewW + cleanViewBtn.Inset, cleanViewBtn.Top, viewW, cleanViewBtn.Height);
            cleanList.SetBounds(0, cleanList.Top, right + S(14), Math.Max(0, p.ClientSize.Height - cleanList.Top));
        }

        void UpdateExportsLbl() => Hints.Set(navTip, namesBtn,
            "Files and folders named like " + (st.CleanupPatterns.Count == 0 ? "(none)" : string.Join(", ", st.CleanupPatterns)) + " are suggested once they're older than 30 days");

        void EditExports()
        {
            using (var d = new DarkInput("Old exports", "Names to suggest once they're older than 30 days, separated by commas. * means anything. For example animelist_*.xml*, *-backup_*.json", string.Join(", ", st.CleanupPatterns), "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                st.CleanupPatterns = d.Value.Split(',').Select(x => x.Trim().Replace("\\", "")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Save();
                UpdateExportsLbl();
                ScanCleanup();
            }
        }

        static string CategoryGlyph(string cat) =>
            cat == Cleanup.Installers ? Glyphs.Of(Kind.Installers) : cat == Cleanup.Exports ? Glyphs.Of(Kind.Documents) :
            cat == Cleanup.Unpacked ? Glyphs.Of(Kind.Archives) : cat == Cleanup.Duplicates ? "" : cat == Cleanup.Lossless ? Glyphs.Of(Kind.Videos) : Glyphs.Clean;

        static List<(string act, string glyph, string tip)> CleanButtons(Suggestion sg)
        {
            var b = new List<(string, string, string)> { ("show", Glyphs.Show, "Show in folder") };
            if (sg.Category == Cleanup.Added) b.Add(("off", Glyphs.Remove, "Take off the list"));
            return b;
        }

        void ScanCleanup()
        {
            if (scanning || busy) return;
            scanning = true;
            cleanList.Empty = "Looking…";
            cleanList.SetRows(new RowItem[0]);
            cleanSub.Text = "Looking through Downloads and your folders…";
            recycleBtn.Text = "Recycle selected"; recycleBtn.Enabled = selectBtn.Enabled = false; recycleBtn.Invalidate(); selectBtn.Invalidate();
            List<Suggestion> found = null;
            Task.Run(() =>
            {
                try
                {
                found = Cleanup.Scan(st, CleanRootsForTest ?? Cleanup.Roots(st), engine.Protected, DateTime.UtcNow);
                try
                {
                    var temps = Cleanup.TempDownloads(st, DlStore.Load(), DlNow, DateTime.UtcNow);
                    found.RemoveAll(f => temps.Any(t => Paths.Same(t.Path, f.Path)));
                    found.InsertRange(0, temps);
                    var mine = CleanList.Load();
                    found.RemoveAll(f => mine.Any(t => Paths.Same(t.Path, f.Path)));
                    found.InsertRange(0, mine);
                }
                catch (Exception ex) { Log.Crash(ex); }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ =>
            {
                if (IsDisposed) return;
                scanning = false;
                suggestions = found ?? new List<Suggestion>();
                if (rescan) { rescan = false; suggestions = null; ScanCleanup(); return; }
                var rows = new List<RowItem>();
                foreach (var g in suggestions.GroupBy(x => x.Category))
                {
                    rows.Add(new RowItem { Header = true, Checkable = true, Title = g.Key, Right = g.Count() + (g.Count() == 1 ? " item" : " items") + " · " + Cleanup.Size(g.Sum(x => x.Size)) });
                    foreach (var sg in g)
                        rows.Add(new RowItem
                        {
                            Checkable = true, Check = sg.Checked, Tag = sg, Glyph = CategoryGlyph(sg.Category),
                            Title = Path.GetFileName(sg.Path) + (sg.IsDir ? "\\" : ""),
                            Sub = Cap(sg.Why) + " · in " + FolderOf(sg.Path),
                            Right = sg.IsDir && sg.Size == 0 ? "" : Cleanup.Size(sg.Size),
                            Buttons = CleanButtons(sg),
                            DragPath = sg.IsDir ? null : sg.Path,
                            Thumb = sg.IsDir ? null : sg.Path,
                        });
                }
                cleanList.Empty = "Nothing to clean up. Nice.";
                cleanList.SetRows(rows);
                UpdateRecycleBtn();
            }, UiTasks.Here);
        }

        // files he picked on the drive page: listed here, ticked, until he recycles them or takes them off
        void ListOnCleanup(List<string> files)
        {
            var asked = files.Select(f => (path: f, owner: Owner(f))).ToList();
            var no = new List<string>(); int ok = 0;
            Work(() =>
            {
                var go = new List<string>();
                foreach (var (path, owner) in asked)
                {
                    string why = CleanList.Refusal(Ops, path, owner);
                    if (why == null) go.Add(path); else no.Add(Path.GetFileName(path) + ": " + why);
                }
                ok = go.Count;
                if (ok > 0) CleanList.Add(go);
                return null;
            }, err =>
            {
                if (err != null) { DarkDialog.Tell(this, "Couldn't list it", err, s); return; }
                if (ok > 0)
                {
                    if (!scanning) suggestions = null; else rescan = true;   // Clean up looks again when he opens it
                    if (page == PCleanup) ScanCleanup();
                    foreach (var r in driveList.Rows) r.Check = false;
                    driveList.Invalidate(); ShowBigBar();
                    Flash((ok == 1 ? "Listed" : ok + " files listed") + " on Clean up. Nothing is deleted until you press Recycle.");
                }
                if (no.Count > 0) DarkDialog.Tell(this, no.Count == 1 ? "That one can't go on Clean up" : no.Count + " can't go on Clean up", string.Join("\n", no.Take(6)) + (no.Count > 6 ? "\nand " + (no.Count - 6) + " more" : ""), s);
            });
        }
        bool rescan;

        void TakeOffCleanup(List<Suggestion> gone)
        {
            try { CleanList.Remove(gone.Select(x => x.Path).ToList()); }
            catch (Exception ex) { DarkDialog.Tell(this, "Couldn't take it off", ex.Message, s); return; }
            suggestions = null;
            ScanCleanup();   // it may still be suggested for a reason of its own
        }

        // Select all / Select none (only what he listed himself starts ticked)
        void SelectAllToggle()
        {
            var items = cleanList.Rows.Where(r => !r.Header && r.Checkable).ToList();
            if (items.Count == 0) return;
            bool all = items.All(r => r.Check);
            foreach (var r in items) r.Check = !all;
            cleanList.Invalidate();
            UpdateRecycleBtn();
        }

        List<Suggestion> Picked() => cleanList.Rows.Where(r => !r.Header && r.Check && r.Tag is Suggestion).Select(r => (Suggestion)r.Tag).ToList();

        void UpdateRecycleBtn()
        {
            var picked = suggestions == null ? new List<Suggestion>() : Picked();
            recycleBtn.Text = picked.Count == 0 ? "Recycle selected" : "Recycle " + picked.Count + " · " + Cleanup.Size(picked.Sum(x => x.Size));
            recycleBtn.Enabled = picked.Count > 0 && !busy;
            var allRows = cleanList.Rows.Where(r => !r.Header && r.Checkable).ToList();
            selectBtn.Text = allRows.Count > 0 && allRows.All(r => r.Check) ? "Select none" : "Select all";
            selectBtn.Enabled = allRows.Count > 0; selectBtn.Invalidate();
            LayoutCleanHeader();
            recycleBtn.Invalidate();
            if (suggestions != null)
                cleanSub.Text = suggestions.Count == 0 ? "Nothing to clean up right now." :
                    suggestions.Count + " suggestions, " + Cleanup.Size(suggestions.Sum(x => x.Size)) + ". Nothing goes until you click Recycle.";
        }

        void RecycleSelected()
        {
            var picked = Picked();
            if (picked.Count == 0) return;
            using (var d = new DarkConfirm("Recycle " + picked.Count + (picked.Count == 1 ? " item?" : " items?"),
                "Sends " + Cleanup.Size(picked.Sum(x => x.Size)) + " to the Recycle Bin. Ctrl+Z brings it back until you empty the bin.", "Recycle", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            int n = 0; long freed = 0;
            Work(() =>
            {
                var stay = new List<string>();
                var go = new List<string>();
                // the ones with a reason of their own first: a duplicate whose other copy goes in the same click is the last one, and stays
                foreach (var sg in picked.OrderBy(x => x.Kept == null ? 0 : x.Category == Cleanup.Duplicates ? 2 : 1))
                {
                    string why = sg.Kept != null && go.Any(g => Paths.Under(sg.Kept, g)) ? sg.Category == Cleanup.Duplicates ? "its other copy goes too" : "its unpacked folder goes too" : Cleanup.Changed(sg);
                    if (why != null) stay.Add(Path.GetFileName(sg.Path) + " stayed: " + why + "."); else go.Add(sg.Path);
                }
                var r = Ops.Recycle(go);   // in History, so Undo brings it back
                foreach (var sg in picked.Where(x => r.Paths.Contains(x.Path))) { n++; freed += sg.Size; }
                stay.AddRange(r.Errors);
                return stay.Count == 0 ? null : string.Join("\n", stay.Take(6)) + (stay.Count > 6 ? "\nand " + (stay.Count - 6) + " more" : "");
            }, err =>
            {
                DarkDialog.Tell(this, "Recycled " + n, (err != null ? err + "\n\n" : "") + "Freed " + Cleanup.Size(freed) + ".", s);
                suggestions = null;
                ScanCleanup();
            });
        }

        // ------------------------------------------------------------ Left alone
        void BuildLeft()
        {
            var p = NewPage("Left alone", "New files Refill saw but didn't move, and why.", out leftSub);
            leftList = new RowList(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)),
                Empty = "Nothing yet. Files Refill decides not to move show up here with the reason." };
            leftList.Act += OnLeftAct;
            leftList.Menu += (it, pt) => LeftMenu(it);
            leftList.FileKeys += ListFileKeys;
            LooksAt(() => leftList, r => (r.Tag as LeftEntry)?.Path);
            p.Controls.Add(leftList);
            var view = ViewBtn(p, leftList, "left", p.Width - S(166), 0, false);
            OnTitle(view);
            void Fit()
            {
                int w = Math.Min(p.ClientSize.Width, ColumnWidth + S(14));
                leftList.SetBounds(0, leftList.Top, w, Math.Max(0, p.ClientSize.Height - leftList.Top));
                view.Left = w - S(14) - view.Width + view.Inset;
            }
            p.Resize += (o, e) => Fit();
            Fit();
        }

        void RefreshLeft(bool force)
        {
            DateTime stamp;
            try { stamp = File.Exists(LeftStore.File) ? File.GetLastWriteTimeUtc(LeftStore.File) : DateTime.MinValue; } catch { return; }
            if (!force && stamp == leftStamp) return;
            leftStamp = stamp;
            var entries = LeftStore.Load().Where(e => Paths.Exists(e.Path)).ToList();
            leftList.SetRows(entries.Select(e =>
            {
                var k = Classifier.ByExtension(e.Path);
                return new RowItem
                {
                    Tag = e, Glyph = k != null ? Glyphs.Of(k.Value) : "",
                    Title = Path.GetFileName(e.Path), Sub = Cap(e.Why) + " · in " + FolderOf(e.Path), Right = Glyphs.When(e.When),
                    Buttons = { ("show", Glyphs.Show, "Show in folder"), ("never", Glyphs.Never, "Never touch this file (hides it here)"), ("sort", Glyphs.Move, "Sort it anyway") },
                    DragPath = e.Path,
                    Thumb = File.Exists(e.Path) ? e.Path : null,
                };
            }));
            leftSub.Text = entries.Count == 0 ? "New files Refill saw but didn't move, and why." : entries.Count + (entries.Any(e => Directory.Exists(e.Path)) ? (entries.Count == 1 ? " item" : " items") : (entries.Count == 1 ? " file" : " files")) + " left where they are. Sort one anyway, or tell Refill to never touch it.";
        }

        void OnLeftAct(RowItem it, string act)
        {
            if (!(it.Tag is LeftEntry e)) return;
            if (act == "show" || act == "open") { if (Paths.Exists(e.Path)) { if (act == "show") ShowInFolder(e.Path); else OpenPath(e.Path); } return; }
            if (act == "never")
            {
                if (!st.NeverTouch.Any(n => Paths.Same(n, e.Path))) st.NeverTouch.Add(e.Path);
                Save(); LeftStore.Forget(e.Path); RefreshRules(); RefreshLeft(true);
                return;
            }
            if (act != "sort") return;
            // off this thread: judging it can mean comparing two big files
            Decision d = null;
            Work(() => { d = engine.Evaluate(e.Path, Mode.Explicit); return null; }, _ => { if (d != null) SortLeft(e, d); });
        }

        void SortLeft(LeftEntry e, Decision d)
        {
            if (d.Verdict == Verdict.Move) { SortAnyway(e.Path, d); return; }
            string unsafeWhy = d.Verdict == Verdict.Wait ? d.Why : engine.SafetyBlock(e.Path);
            if (unsafeWhy != null)
            {
                DarkDialog.Tell(this, "Better leave it", Path.GetFileName(e.Path) + ": " + unsafeWhy + ". Moving it could break something" + (d.Verdict == Verdict.Wait ? " or a download" : "") + ".", s);
                return;
            }
            // not a type Refill knows (or a program): he picks the folder
            TargetMenu("Sort " + Path.GetFileName(e.Path) + " into", (kind, custom) =>
                SortAnyway(e.Path, new Decision { Verdict = Verdict.Move, Kind = kind, Custom = custom, Why = "you sorted it", Site = Zone.Site(e.Path) }), true);
        }

        // a menu of the type folders (built-in and his own); onlyOn = hide the switched-off ones
        void TargetMenu(string head, Action<Kind, string> pick, bool onlyOn, Func<Kind, string, bool> skip = null)
        {
            var menu = Menus.Make(s);
            menu.Head(head, s);
            foreach (var k in Kinds.All.Where(k => k != Kind.Folders && (!onlyOn || st.Types[k].On)))
            {
                var kind = k;
                if (skip != null && skip(k, null)) continue;
                menu.Item(st.Name(k) + (st.Types[k].On ? "" : "  (off)"), () => pick(kind, null), s);
            }
            var mine = MyTypes.Where(c => (!onlyOn || c.On) && (skip == null || !skip(Kind.Custom, c.Name))).ToList();
            if (mine.Count > 0) menu.Sep(s);
            foreach (var c in mine)
            {
                var name = c.Name;
                menu.Item(c.Name + (c.On ? "" : "  (off)"), () => pick(Kind.Custom, name), s);
            }
            menu.Pop();
        }

        void SortAnyway(string path, Decision d)
        {
            Work(() => { var r = engine.Sort(path, d); return r != null && r.State == MoveState.Done ? null : "Refill couldn't move it" + (r?.Error != null ? ": " + r.Error : "."); }, err =>
            {
                if (err != null) { DarkDialog.Tell(this, "Couldn't sort it", err, s); return; }
                LeftStore.Forget(path);
                RefreshLeft(true);
            });
        }

        string RuleTarget(Rule r)
        {
            if (r.Kind != Kind.Custom) return st.Name(r.Kind) + (st.Types[r.Kind].On ? "" : " (turned off)");
            var c = st.FindCustom(r.Custom);
            return c == null ? r.Custom + " (type removed, so the rule does nothing)" : c.Name + (c.On ? "" : " (turned off)");
        }

        void NeverMenu()
        {
            var menu = Menus.Make(s);
            menu.Head("Never touch", s);
            menu.Item("A file…", AddNeverFile, s);
            menu.Item("A folder…", AddNeverFolder, s);
            menu.Item("Files named like…", AddNeverPattern, s);
            menu.Pop();
        }

        // websites he uses: one click makes the rule
        static readonly (string site, Kind kind, string custom)[] SitePresets =
        {
            ("nexusmods.com", Kind.Archives, null),
            ("ppy.sh", Kind.Custom, "osu!"),
            ("docs.google.com", Kind.Documents, null),
            ("googleusercontent.com", Kind.Documents, null),
            ("pinterest.com", Kind.Images, null),
            ("pinimg.com", Kind.Images, null),
            ("app.clipchamp.com", Kind.Videos, null),
            ("blackboard.com", Kind.Documents, null),
            ("instructure.com", Kind.Documents, null),
        };

        void WebsiteMenu()
        {
            var menu = Menus.Make(s);
            menu.Head("Websites you use", s);
            int n = 0;
            foreach (var pr in SitePresets.Concat(st.ClassSites.Select(x => (site: x, kind: Kind.Documents, custom: (string)null))))
            {
                var p = pr;
                if (p.custom == "osu!" && !osuOn) continue;
                if (st.Rules.Any(r => r.BySite && string.Equals(r.Pattern, p.site, StringComparison.OrdinalIgnoreCase))) continue;
                string to = p.kind == Kind.Custom ? p.custom : st.Name(p.kind);
                menu.Item(p.site + "   →  " + to, () => AddPreset(p.site, p.kind, p.custom), s);
                n++;
            }
            if (n > 0) menu.Sep(s);
            menu.Item("Another website…", () => EditRule(null, true), s, true);
            menu.Pop();
        }

        void AddPreset(string site, Kind kind, string custom)
        {
            if (kind == Kind.Custom && st.FindCustom(custom) == null)
            {
                // the osu! type isn't there yet: make it (same endings as "+ Type" offers)
                var sug = CustomType.Suggested.FirstOrDefault(x => x.Name == custom);
                if (sug != null) { st.Custom.Add(new CustomType { Name = sug.Name, Folder = sug.Folder, Exts = sug.Exts.ToList() }); RebuildFolders(); RefreshCards(); }
            }
            st.Rules.Add(new Rule { BySite = true, Pattern = site, Kind = kind, Custom = kind == Kind.Custom ? custom : null });
            Save();
            RefreshRules();
        }

        // add (rule == null) or change a rule: the pattern first, then the folder
        void EditRule(Rule rule, bool bySite)
        {
            string title = bySite ? "Files from a website" : "Files named like…";
            string help = bySite ? "The website a file came from, like nexusmods.com (its subdomains count too). Refill reads it from the download mark Windows puts on downloads."
                                 : "* means anything, ? one letter, letter case doesn't matter. For example *_emote_*.png or Rocket League*.mp4";
            using (var d = new DarkInput(title, help, rule?.Pattern ?? "", "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                string pattern = d.Value.Replace("\\", "");
                if (bySite) pattern = Zone.HostOf(pattern.Contains("://") ? pattern : "https://" + pattern) ?? pattern;
                TargetMenu("Send them to", (kind, custom) =>
                {
                    if (rule != null) st.Rules.Remove(rule);
                    st.Rules.Add(new Rule { BySite = bySite, Pattern = pattern, Kind = kind, Custom = custom });
                    Save();
                    RefreshRules();
                }, false);
            }
        }

        // ------------------------------------------------------------ his own types ("+ Type" on the Folders page)
        void AddTypeMenu()
        {
            var menu = Menus.Make(s);
            var left = CustomType.Suggested.Where(x => st.FindCustom(x.Name) == null && (osuOn || !x.IsOsu)).ToList();
            if (left.Count > 0) menu.Head("Ready-made", s);
            foreach (var sug in left)
            {
                var c = sug;
                menu.Item(c.Name + "   (" + string.Join(" ", c.Exts) + ")", () => AddCustom(new CustomType { Name = c.Name, Folder = c.Folder, Exts = c.Exts.ToList() }), s);
            }
            if (left.Count > 0) menu.Sep(s);
            menu.Item("Your own…", () => EditCustom(null), s, true);
            menu.Pop();
        }

        void AddCustom(CustomType c)
        {
            // files with these endings that a built-in type takes would now go here instead: say so
            var taken = c.Exts.Where(e => Classifier.ByExtension("x" + e) != null).ToList();
            if (taken.Count > 0)
                using (var d = new DarkConfirm("Add " + c.Name + "?", string.Join(" ", taken) + " files will go to " + c.Folder + " instead of " + string.Join(", ", taken.Select(e => st.Name(Classifier.ByExtension("x" + e).Value)).Distinct()) + ".", "Add", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
            st.Custom.Add(c);
            Save();
            RebuildFolders();
            RefreshCards();
        }

        // a new type (c == null) or a change: name, then endings, then folder
        void EditCustom(CustomType c)
        {
            string name, folder; List<string> exts;
            using (var d = new DarkInput(c == null ? "New type" : "Change " + c.Name, "Its name, shown on Home and in History. For example Fonts or Backups.", c?.Name ?? "", "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                name = d.Value.Replace("|", "");
            }
            if (st.Custom.Any(x => x != c && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) { DarkDialog.Tell(this, "Already there", "You already have a type called " + name + ".", s); return; }
            using (var d = new DarkInput("File endings", "Separated by spaces, like .osz .osk .osr (the dot is optional).", c == null ? "" : string.Join(" ", c.Exts), "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                exts = CustomType.ParseExts(d.Value);
                if (exts.Count == 0) { DarkDialog.Tell(this, "No endings", "Add at least one file ending, like .osz", s); return; }
            }
            using (var d = new DarkInput("Folder", "A folder inside your files folder (made when the first file arrives). Same name as another type = they share it.", c?.Folder ?? name, c == null ? "Add type" : "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                folder = d.Value.Trim().TrimEnd('\\', '/').Replace("|", "");
                if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || (!Path.IsPathRooted(folder) && folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) { DarkDialog.Tell(this, "Not a folder name", folder, s); return; }
            }
            if (c == null) { AddCustom(new CustomType { Name = name, Exts = exts, Folder = folder }); return; }
            foreach (var r in st.Rules.Where(r => r.Kind == Kind.Custom && string.Equals(r.Custom, c.Name, StringComparison.OrdinalIgnoreCase))) r.Custom = name;
            c.Name = name; c.Exts = exts; c.Folder = folder;
            Save();
            RebuildFolders();
            RefreshCards();
        }

        int statsAsk;   // only the newest count is shown: a slow earlier one can't overwrite it
        void RefreshStats()
        {
            if (!SetUp) return;
            var all = hist.All.ToList();
            var stCopy = st; var mine = st.Custom.ToList();   // his types as they are now: he may change them while this counts
            var dl = dlItems?.ToList();
            StatsData d = null;
            bool drives = !forTest;   // the tests never walk a real drive
            if (drives) LookAtNewDrives();
            int ask = ++statsAsk;
            var made = System.Threading.Tasks.Task.Run(() =>
            {
                try { d = MakeStats(all, stCopy, dl, mine); if (drives) d.Drives = DriveLines(); } catch (Exception ex) { Log.Crash(ex); }
            });
            // the first time there is nothing to show meanwhile: most often it is worked out within the blink before the page comes in
            if (statsData == null && !forTest) try { if (made.Wait(250) && d != null) ShowStats(d); } catch (Exception hid) { Log.Hidden(hid); }
            made.ContinueWith(_ => { FollowedUp(); if (ask == statsAsk && !IsDisposed) ShowStats(d ?? new StatsData { Failed = true }); }, UiTasks.Here);
        }

        public static StatsData MakeStats(List<MoveRecord> all, Settings st, List<DlItem> dl = null, List<CustomType> types = null)
        {
            var d = new StatsData();
            if (dl != null) d.Downloaded = DlStats.Bars(dl, DateTime.Now);
            var now = DateTime.UtcNow;
            var done = all.Where(m => m.State == MoveState.Done).ToList();
            // "this week" starts on Monday and "this month" on the 1st, as the weekly chart and the download figures do
            DateTime today = now.ToLocalTime().Date, week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), month = new DateTime(today.Year, today.Month, 1);
            d.Week = done.Count(m => m.When.ToLocalTime() >= week);
            d.Month = done.Count(m => m.When.ToLocalTime() >= month);
            d.Total = done.Count;
            d.Undone = all.Count(m => m.State == MoveState.Undone);

            foreach (var dir in Kinds.All.Where(k => st.Types[k].On).Select(k => (k, dir: st.TargetDir(k))).GroupBy(x => Paths.Full(x.dir), StringComparer.OrdinalIgnoreCase))
            {
                long size = 0; int n = 0;
                try
                {
                    if (dir.Any(x => x.k == Kind.Folders)) { if (Directory.Exists(dir.Key)) FileOps.Walk(dir.Key, f => { if (f is FileInfo file) { size += file.Length; n++; } return true; }); }
                    else if (Directory.Exists(dir.Key)) foreach (var f in new DirectoryInfo(dir.Key).EnumerateFiles()) { size += f.Length; n++; }
                }
                catch (Exception hid) { Log.Hidden(hid); }
                d.Space.Add((st.Name(dir.First().k), size, n == 0 ? "empty" : Cleanup.Size(size)));
            }
            foreach (var c in (types ?? st.Custom).Where(c => c.On && (!c.IsOsu || OsuSettings.Load().On)))
            {
                long size = 0; int n = 0;
                try { string dir = st.CustomDir(c); if (Directory.Exists(dir)) foreach (var f in new DirectoryInfo(dir).EnumerateFiles()) { size += f.Length; n++; } } catch (Exception hid) { Log.Hidden(hid); }
                d.Space.Add((c.Name, size, n == 0 ? "empty" : Cleanup.Size(size)));
            }
            d.Space = d.Space.OrderByDescending(x => x.value).ToList();

            DateTime monday = DateTime.Now.Date.AddDays(-(((int)DateTime.Now.DayOfWeek + 6) % 7));
            for (int i = 0; i <= 7; i++)
            {
                DateTime from = monday.AddDays(-7 * i), to = from.AddDays(7);
                int n = done.Count(m => { var t = m.When.ToLocalTime(); return t >= from && t < to; });
                d.Weeks.Add((i == 0 ? "This week" : i == 1 ? "Last week" : from.ToString("d MMM"), n, n.ToString()));
            }

            foreach (var g in done.GroupBy(m => m.Kind == Kind.Custom ? (m.Custom ?? "Your types") : st.Name(m.Kind)).OrderByDescending(g => g.Count()))
                d.Types.Add((g.Key, g.Count(), g.Count().ToString()));
            foreach (var g in done.Where(m => !string.IsNullOrEmpty(m.Site)).GroupBy(m => m.Site, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Take(6))
                d.Sites.Add((g.Key, g.Count(), g.Count().ToString()));
            return d;
        }
    }
}
