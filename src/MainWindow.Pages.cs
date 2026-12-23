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
        const int PFolders = 2, PGallery = 3, PStats = 4, PRules = 5, PCleanup = 6, PLeft = 7, PHistory = 8;   // sidebar order (PDownloads = 1)

        // Gallery
        GalleryView gallery; Label gallerySub; string galleryFilter = "all"; readonly List<FlatBtn> galleryChips = new List<FlatBtn>(); readonly Dictionary<FlatBtn, Font> chipFont = new Dictionary<FlatBtn, Font>(); FlatBtn pourChip; bool pourShown = true;
        VideoPlayer player;
        public string PourFolderForTest;
        public List<DlItem> GalleryDownloadsForTest;   // the Gallery's Downloads chip in tests: these instead of the real downloads list   // the offscreen render never reads his real Pour folder
        // Clean up
        RowList cleanList; Label cleanSub, exportsLbl; FlatBtn recycleBtn, scanBtn, selectBtn; List<Suggestion> suggestions; bool scanning;
        // Left alone
        RowList leftList; Label leftSub; DateTime leftStamp;
        // Rules
        RowList rulesList; Label rulesSub;
        // Stats
        StatsView stats;

        void PageShown(int i)
        {
            if (i == PDownloads) DownloadsShown();
            else if (i == PGallery) { RefreshGallery(); if (!forTest) gallery.Focus(); }
            else if (i == PCleanup && suggestions == null) ScanCleanup();
            else if (i == PLeft) RefreshLeft(true);
            else if (i == PRules) RefreshRules();
            else if (i == PStats) RefreshStats();
        }

        // called by the 2 s timer
        void TickPages(bool historyChanged)
        {
            if (page == PLeft) RefreshLeft(false);
            if (historyChanged && page == PGallery) RefreshGallery();
            if (historyChanged && page == PStats) RefreshStats();
            if (historyChanged && page == PDownloads) ShowDownloads();   // "Sorted into …" under a finished download
        }

        static string FolderOf(string path) => Path.GetFileName(Path.GetDirectoryName(path) ?? "") ?? "";

        // ------------------------------------------------------------ Gallery
        void BuildGallery()
        {
            var p = NewPage("Gallery", "", out gallerySub);
            foreach (var (label, key) in new[] { ("All", "all"), (st.Name(Kind.Images), "images"), (st.Name(Kind.Logos), "logos"), (st.Name(Kind.PFPs), "pfps"), (st.Name(Kind.Videos), "videos"), (st.Name(Kind.Audio), "audio"), ("Downloads", "downloads"), ("Pour", "pour") })
            {
                var k = key;
                int textW = ChipTextW(label);
                var chip = Btn(p, label, 0, S(72), Math.Max(S(50), textW + S(24)), () => { galleryFilter = k; RefreshGallery(); }, k == "all");
                chip.Tag = k;
                chipText[chip] = textW;
                galleryChips.Add(chip);
                if (k == "pour") pourChip = chip;
            }
            AddLinkedChips(p);   // 2.2.0: one chip for each linked folder
            pourChip.Visible = pourShown;   // a rebuild (zoom) keeps what the last refresh found
            chipRow = p;
            p.Resize += (o, e) => LayoutChips();
            p.VisibleChanged += (o, e) => { if (p.Visible) LayoutChips(); };   // resized while another page was on show
            LayoutChips();
            gallery = new GalleryView(s) { Location = new Point(0, S(160)), Size = new Size(p.Width, p.Height - S(160)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            gallery.Open += GalleryOpen;
            gallery.Menu += GalleryMenu;
            gallery.Recycle += RecycleImage;
            gallery.Hide += HideCard;
            p.Controls.Add(gallery);
            BuildGalleryTools(p);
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
        LinkedIndex MakeLinkIndex()
        {
            var ix = new LinkedIndex(() => st.Linked.ToList(), a => { try { if (IsDisposed) return; if (forTest || !IsHandleCreated) a(); else BeginInvoke(a); } catch (Exception hid) { Log.Hidden(hid); } });
            ix.Changed += LinkedChanged;
            return ix;
        }
        void LinkedChanged()
        {
            if (IsDisposed) return;
            try
            {
                if (page == PGallery && (galleryFilter.StartsWith("link:") || galleryFilter == "downloads")) RefreshGallery();
                ShowLinkedState();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void AddLinkedChips(Control p)
        {
            foreach (var c in linkChips) { galleryChips.Remove(c); chipText.Remove(c); if (chipFont.TryGetValue(c, out var f)) { f.Dispose(); chipFont.Remove(c); } try { p.Controls.Remove(c); c.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }
            linkChips.Clear();
            foreach (var lf in st.Linked.Where(x => x.Gallery))
            {
                string key = lf.ChipKey, label = lf.Label;
                int textW = ChipTextW(label);
                var chip = Btn(p, label, 0, S(72), Math.Max(S(50), textW + S(24)), () => { galleryFilter = key; RefreshGallery(); }, false);
                chip.Tag = key;
                chipText[chip] = textW;
                galleryChips.Add(chip);
                linkChips.Add(chip);
            }
        }

        // the list changed (a folder added, taken off, renamed, or one of its switches turned): the chips, the index and the page follow
        void LinkedFoldersChanged(bool save = true, bool rows = false)
        {
            if (save) Save(false);
            if (chipRow != null) { AddLinkedChips(chipRow); LayoutChips(); }
            LinkIdx.RefreshAsync();
            if (page == PGallery) RefreshGallery();
            if (rows) RebuildLinkedRows();   // a folder came, went or was renamed: its card. A switch on a card only changes what is shown.
            else ShowLinkedState();
        }

        // a folder to link: the picker, then the rules (once only), then it starts to be watched
        public string AddLinkedFolder(string path, bool announce = true)
        {
            string why = LinkedFolders.AddProblem(st.Linked, path);
            if (why != null) { if (announce && !forTest) DarkDialog.Tell(this, "Can't link that folder", why, s); return why; }
            var lf = new LinkedFolder { Id = LinkedFolder.NewId(), Path = Paths.Full(path), Audio = true, Other = true };   // a new link shows every kind
            st.Linked.Add(lf);
            LinkedFoldersChanged(true, true);
            return null;
        }

        void PickLinkedFolder()
        {
            string f = FolderPicker.Pick(this, "Link a folder to the Gallery", null);
            if (string.IsNullOrEmpty(f)) return;
            AddLinkedFolder(f);
        }

        public void RemoveLinkedFolder(LinkedFolder lf)
        {
            if (!st.Linked.Remove(lf)) return;
            LinkedFoldersChanged(true, true);   // the index drops its watcher; the folder and its files are not touched
        }

        public void GalleryFilterForTest(string f) { galleryFilter = f; RefreshGallery(); }
        internal Font[] ChipFontsForTest => galleryChips.Select(c => c.Font).ToArray();

        readonly Dictionary<FlatBtn, int> chipText = new Dictionary<FlatBtn, int>(); Control chipRow;

        // measured in the selected chip's heavier font, so picking a chip never cuts its name
        static int ChipTextW(string label)
        {
            using (var f = Theme.UiSemi(10f)) return TextRenderer.MeasureText(label, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        }
        internal IReadOnlyList<FlatBtn> GalleryChipsForTest => galleryChips;
        internal void LinkedFoldersChangedForTest() => LinkedFoldersChanged(false);
        internal int ChipNameWidthForTest(FlatBtn c) => chipText[c];

        // one row of chips; on a narrow window the padding shrinks, then only the longest names are cut, so every chip stays on screen
        void LayoutChips()
        {
            var shown = galleryChips.Where(c => c != pourChip || pourShown).ToList();   // not c.Visible: that is false while the page is hidden
            if (shown.Count == 0 || chipRow == null) return;
            int avail = chipRow.ClientSize.Width, text = shown.Sum(c => chipText[c]);
            int gap = avail - text >= S(16) * shown.Count + S(6) * (shown.Count - 1) ? S(6) : S(4);   // the smallest window at a high zoom: tighter still
            int ChipW(FlatBtn c, int pad) => Math.Max(pad >= S(24) ? S(50) : 0, chipText[c] + pad);   // short chips like All keep a decent size when there's room
            int pad = S(24);
            int Row(int most) => shown.Sum(c => Math.Min(most, ChipW(c, pad))) + gap * (shown.Count - 1);
            while (pad > S(16) && Row(int.MaxValue) > avail) pad--;   // a button keeps 6 px of its width clear on each side
            int cap = shown.Max(c => ChipW(c, pad));
            while (cap > S(44) && Row(cap) > avail) cap--;
            int x = 0;
            foreach (var c in shown) { c.Width = Math.Min(cap, ChipW(c, pad)); c.Left = x; x += c.Width + gap; }
        }

        // Pour's download folder, if it exists (the Pour chip only shows then)
        string PourDir()
        {
            string d = forTest ? PourFolderForTest : Engine.PourFolder();
            try { return !string.IsNullOrEmpty(d) && Directory.Exists(d) ? d : null; } catch { return null; }
        }

        // a click: videos and songs open in his default player (Settings > Open media in default player), or play right here when that's off; images open in his photo app
        public string GalleryRouteForTest;   // tests: what the last Gallery click did (player, default, folder, open)
        public void GalleryOpenForTest(string path) => GalleryOpen(path);
        void GalleryOpen(string path)
        {
            if (FolderModeOf() != null && Directory.Exists(path)) { GoFolder(path); return; }
            bool media = GalleryItem.IsPlayable(path);
            string route = media ? (st.ExtPlayer ? "default" : "player") : (galleryFilter == "downloads" || galleryFilter.StartsWith("link:")) && GalleryItem.IsProgram(path) ? "folder" : "open";
            if (forTest) { GalleryRouteForTest = route; return; }
            if (route == "player") PlayVideo(path);
            else if (route == "folder") ShowInFolder(path);   // a click never starts an installer
            else OpenPath(path);   // his default app for it (the default player for videos and songs)
        }

        void PlayVideo(string path)
        {
            if (forTest) return;
            if (!File.Exists(path)) { RefreshGallery(); return; }
            ClosePlayer();
            player = new VideoPlayer(path, s) { Bounds = ClientRectangle, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            player.Closed += () => BeginInvoke((Action)ClosePlayer);
            player.OpenOutside += OpenPath;
            Controls.Add(player);
            player.BringToFront();
            player.Start();
        }

        // the player lets go of the file here, so Move / Recycle work straight after
        void ClosePlayer()
        {
            var p = player; player = null;
            if (p == null) return;
            p.Stop();
            Controls.Remove(p);
            p.Dispose();
            gallery?.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            int zoom = ZoomKey(keyData);
            if (zoom != 0) { try { if (zoom == 2) SetZoom(100); else StepZoom(zoom); } catch (Exception ex) { Log.Crash(ex); } return true; }
            if (player != null)
            {
                try { if (player.HandleKey(keyData)) return true; } catch (Exception ex) { Log.Crash(ex); }
                if ((keyData & Keys.Control) != 0) return true;   // no page switching behind the player
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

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
            readonly MainWindow w; int acc;
            public ZoomWheel(MainWindow window) { w = window; }
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != 0x020A) return false;   // WM_MOUSEWHEEL
                long wp = m.WParam.ToInt64();
                if ((wp & 0x0008) == 0) return false;   // MK_CONTROL
                if (w.IsDisposed || !w.IsHandleCreated || !w.Owns(m.HWnd)) return false;
                acc += (short)((wp >> 16) & 0xFFFF);
                try
                {
                    while (acc >= 120) { acc -= 120; w.StepZoom(+1); }
                    while (acc <= -120) { acc += 120; w.StepZoom(-1); }
                }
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

        void HookZoomWheel()
        {
            if (zoomWheel == null && !forTest) { zoomWheel = new ZoomWheel(this); Application.AddMessageFilter(zoomWheel); }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (zoomWheel != null) { Application.RemoveMessageFilter(zoomWheel); zoomWheel = null; }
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
            menu.Item("Quick look  (Space)", () => { gallery.Pick(path); GalleryAct("look"); }, s);
            if (Unpack.IsArchive(path)) menu.Item("What's inside…", () => ZipBox(path), s);
            ConvertToSub(menu, one);
            if (!it.Pour && !it.Dl && !it.Linked)   // Pour's folder and linked folders are browse only: Refill never sorts out of them
            {
                var places = new List<(string, Action)>();
                foreach (var k in it.Audio ? new[] { Kind.Audio } : it.Video ? new[] { Kind.Videos } : new[] { Kind.Images, Kind.Logos, Kind.PFPs })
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
                Cleanup.Size(fi.Length) + "  ·  " + fi.Extension.TrimStart('.').ToUpperInvariant() + (it.Audio ? " audio\n" : " video\n") +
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
                dims + "\n" + Cleanup.Size(fi.Length) + "  ·  " + fi.Extension.TrimStart('.').ToUpperInvariant() + "\n" +
                "Changed " + fi.LastWriteTime.ToString("d MMM yyyy, HH:mm") + (string.IsNullOrEmpty(site) ? "" : "\nFrom " + site) + "\n\n" + fi.FullName, s);
        }

        // the bin button on a card: the same Delete as the menu (a question, the Recycle Bin, Undo)
        void RecycleImage(string path)
        {
            if (!File.Exists(path)) { RefreshGallery(); return; }
            DeleteFilesAsk(new[] { path });
        }

        void RefreshGallery()
        {
            if (!SetUp) return;
            string pour = PourDir();
            if (pourShown != (pour != null)) { pourShown = pour != null; pourChip.Visible = pourShown; LayoutChips(); }
            if (galleryFilter == "pour" && !pourShown) galleryFilter = "all";
            if (galleryFilter.StartsWith("link:") && !linkChips.Any(c => (c.Tag as string) == galleryFilter)) galleryFilter = "all";   // that folder was taken off the list
            foreach (var c in galleryChips)
            {
                bool on = (c.Tag as string) == galleryFilter;
                if (c.Primary == on && chipFont.ContainsKey(c)) continue;   // same look: keep its font (a new one each refresh leaked GDI handles)
                c.Primary = on;
                chipFont.TryGetValue(c, out var old);
                c.Font = chipFont[c] = on ? Theme.UiSemi(10f) : Theme.Ui(10f);
                old?.Dispose();
                c.Invalidate();
            }

            if (gallery.ContainsFocus == false && ActiveControl is FlatBtn chipOn && galleryChips.Contains(chipOn) && !forTest) gallery.Focus();
            if (ShowFolderView()) return;
            var list = TagKeep(GalleryItems(galleryFilter, pour)).ToList();
            foreach (var i in list) i.Section = "";
            gallery.SetItems(list);
            int songs = list.Count(i => i.Audio), videos = list.Count(i => i.Video) - songs, files = list.Count(i => i.Doc), images = list.Count - videos - songs - files;
            string Many(int n, string one, string many) => n > 0 ? n + " " + (n == 1 ? one : many) : null;
            string counts = string.Join(", ", new[] { Many(images, "image", "images"), Many(videos, "video", "videos"), Many(songs, "song", "songs"), Many(files, files == list.Count ? "file" : "other file", files == list.Count ? "files" : "other files") }.Where(x => x != null));
            var linkedNow = galleryFilter.StartsWith("link:") ? st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter) : null;
            gallery.Empty = linkedNow != null ? (LinkIdx.StateOf(linkedNow.Id) == LinkedIndex.State.Missing ? LinkedFolders.WhyMissing(linkedNow.Path) : "Nothing to show in " + linkedNow.Label + " yet.") : galleryFilter == "downloads" ? "Nothing downloaded yet." : galleryFilter == "pour" ? "Nothing in Pour's folder yet." : galleryFilter == "videos" ? "No videos sorted yet." : galleryFilter == "audio" ? "No audio sorted yet." : "Nothing sorted here yet.";
            gallerySub.Text = linkedNow != null
                ? (list.Count == 0 ? "Files in " + Short(linkedNow.Path) + " show up here where they are. Refill never moves, renames or deletes them." : counts + "  ·  in " + Short(linkedNow.Path) + ", never moved  ·  click to " + (images + files == 0 ? "play" : videos + songs == 0 ? "open" : "open or play") + ", right-click for more")
                : list.Count == 0
                ? (galleryFilter == "downloads" ? (st.DlHistory ? "Every file that lands in Downloads, from any app, shows up here, whatever its type." : "Every file you download on the Downloads page shows up here, whatever its type.") : galleryFilter == "pour" ? "Videos and songs you download with Pour show up here (" + Short(pour) + ")." : "Images, logos, PFPs, videos and audio Refill sorted show up here.")
                : galleryFilter == "downloads" ? list.Count + (list.Count == 1 ? " file" : " files") + " you downloaded  ·  click to open" + (videos + songs > 0 ? " or play" : "") + ", right-click for more, drag into a folder or a chat"
                : counts + "  ·  click to " + (images + files == 0 ? "play" : videos + songs == 0 ? "open" : "open or play") + ", right-click for more, drag into Discord";
        }

        // what the Gallery shows for a chip: newest first, at most 600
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
                    try { foreach (var sub in d.EnumerateDirectories()) if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) todo.Push(sub); } catch (Exception hid) { Log.Hidden(hid); }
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
                        bool isVideo = video && Classifier.VideoExt.Contains(f.Extension), isAudio = audio && Classifier.AudioExt.Contains(f.Extension);
                        bool ok = video || audio ? isVideo || isAudio : Classifier.ImageExt.Contains(f.Extension) || Classifier.LogoExt.Contains(f.Extension);
                        if (ok) items.Add(new GalleryItem { Path = f.FullName, Kind = isAudio ? Kind.Audio : k, Video = isVideo || isAudio, Audio = isAudio, Pour = pour, When = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc });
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
            if (filter == "pour") Scan(pourDir, Kind.Videos, true, true, true);   // Pour's videos and its mp3s
            if (filter == "downloads") { Downloaded(items, FilesUnder); items.AddRange(LinkIdx.HistoryCards()); }   // a linked folder that asked to be on this chip
            if (filter.StartsWith("link:")) items.AddRange(LinkIdx.Cards(filter.Substring(5)));
            return items.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderByDescending(i => i.When).Take(filter.StartsWith("link:") ? 5000 : 600).ToList();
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
                    if (p.Length == 0) continue;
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
        // Each card follows its file (by its NTFS id, then by Refill's own moves); a file that's gone keeps a "Deleted" card.
        void Landed(List<GalleryItem> items, HashSet<string> seen)
        {
            try
            {
                var shown = DlHistory.Update(l =>
                {
                    bool changed = false;
                    var top = l.Where(x => !x.Hidden && !x.Key.StartsWith("dl:")).OrderByDescending(x => x.When).Take(600).ToList();
                    foreach (var f in top) changed |= DlHistory.Follow(f, (p, since) => WhereNow(p, since));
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
            recycleBtn = Btn(p, "Recycle selected", p.Width - S(200) - S(12), S(6), S(200), RecycleSelected, true, true);
            scanBtn = Btn(p, "Look again", p.Width - S(200) - S(12) - S(130), S(6), S(122), ScanCleanup, false, true);
            selectBtn = Btn(p, "Select all", p.Width - S(200) - S(12) - S(130) - S(130), S(6), S(122), SelectAllToggle, false, true);
            exportsLbl = Lbl(p, "", 0, S(72), p.Width - S(170) - S(174), S(32), Theme.Sub, fSmall);
            exportsLbl.TextAlign = ContentAlignment.MiddleLeft;
            Btn(p, "Edit names…", p.Width - S(150) - S(12), S(72), S(150), EditExports, false, true);
            cleanList = new RowList(s) { Location = new Point(0, S(116)), Size = new Size(p.Width, p.Height - S(116)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Empty = "Looking…" };
            cleanList.Checked += UpdateRecycleBtn;
            cleanList.Act += (it, act) => { if (act == "show" && it.Tag is Suggestion sg) ShowInFolder(sg.Path); else if (act == "open" && it.Tag is Suggestion so) OpenPath(so.Path); };
            cleanList.Menu += (it, pt) => CleanMenu(it);
            cleanList.FileKeys += ListFileKeys;
            p.Controls.Add(cleanList);
            ViewBtn(p, cleanList, "cleanup", p.Width - S(150) - S(12) - S(8) - S(166), S(72));
            UpdateExportsLbl();
            cleanTitle = p.Controls[0];
            p.Resize += (o, e) => LayoutCleanHeader();
            LayoutCleanHeader();
        }

        Control cleanTitle;

        // the three buttons beside the title: full width when there's room, snug to their text on a narrow (or zoomed) window
        void LayoutCleanHeader()
        {
            if (cleanTitle == null || recycleBtn == null) return;
            var p = recycleBtn.Parent;
            var btns = new[] { selectBtn, scanBtn, recycleBtn };
            int[] full = { S(122), S(122), S(200) };
            int gap = S(8), right = p.ClientSize.Width - S(12), avail = right - cleanTitle.Right - S(16);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int[] snug = btns.Select(b => TextRenderer.MeasureText(b.Text, fBody, Size.Empty, flags).Width + S(28)).ToArray();
            int fullSum = full.Sum() + gap * 2, snugSum = snug.Sum() + gap * 2;
            int x = right;
            for (int i = btns.Length - 1; i >= 0; i--)
            {
                int w = avail >= fullSum ? full[i] : snugSum >= fullSum ? snug[i] : snug[i] + (full[i] - snug[i]) * Math.Max(0, avail - snugSum) / Math.Max(1, fullSum - snugSum);
                x -= w;
                btns[i].SetBounds(x, btns[i].Top, w, btns[i].Height);
                x -= gap;
            }
        }

        void UpdateExportsLbl() =>
            exportsLbl.Text = "Old exports: files and folders named like " + (st.CleanupPatterns.Count == 0 ? "(none)" : string.Join(", ", st.CleanupPatterns)) + ", older than 30 days";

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
                }
                catch (Exception ex) { Log.Crash(ex); }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ =>
            {
                if (IsDisposed) return;
                scanning = false;
                suggestions = found ?? new List<Suggestion>();
                var rows = new List<RowItem>();
                foreach (var g in suggestions.GroupBy(x => x.Category))
                {
                    rows.Add(new RowItem { Header = true, Checkable = true, Title = g.Key, Right = g.Count() + (g.Count() == 1 ? " item" : " items") + "  ·  " + Cleanup.Size(g.Sum(x => x.Size)) });
                    foreach (var sg in g)
                        rows.Add(new RowItem
                        {
                            Checkable = true, Check = sg.Checked, Tag = sg, Glyph = CategoryGlyph(sg.Category),
                            Title = Path.GetFileName(sg.Path) + (sg.IsDir ? "\\" : ""),
                            Sub = sg.Why + "  ·  in " + FolderOf(sg.Path),
                            Right = sg.IsDir && sg.Size == 0 ? "" : Cleanup.Size(sg.Size),
                            Buttons = { ("show", Glyphs.Show, "Show in folder") },
                            DragPath = sg.IsDir ? null : sg.Path,
                            Thumb = sg.IsDir ? null : sg.Path,
                        });
                }
                cleanList.Empty = "Nothing to clean up. Nice.";
                cleanList.SetRows(rows);
                UpdateRecycleBtn();
            }, UiTasks.Here);
        }

        // Select all / Select none (everything starts unticked)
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
            recycleBtn.Text = picked.Count == 0 ? "Recycle selected" : "Recycle " + picked.Count + "  ·  " + Cleanup.Size(picked.Sum(x => x.Size));
            recycleBtn.Enabled = picked.Count > 0 && !busy;
            var allRows = cleanList.Rows.Where(r => !r.Header && r.Checkable).ToList();
            selectBtn.Text = allRows.Count > 0 && allRows.All(r => r.Check) ? "Select none" : "Select all";
            selectBtn.Enabled = allRows.Count > 0; selectBtn.Invalidate();
            LayoutCleanHeader();
            recycleBtn.Invalidate();
            if (suggestions != null)
                cleanSub.Text = suggestions.Count == 0 ? "Nothing to clean up right now." :
                    suggestions.Count + " suggestions, " + Cleanup.Size(suggestions.Sum(x => x.Size)) + ". Tick what can go, or Select all; nothing goes until you click Recycle.";
        }

        void RecycleSelected()
        {
            var picked = Picked();
            if (picked.Count == 0) return;
            using (var d = new DarkConfirm("Recycle " + picked.Count + (picked.Count == 1 ? " item?" : " items?"),
                "Sends " + Cleanup.Size(picked.Sum(x => x.Size)) + " to the Recycle Bin. You can get anything back from there until you empty it.", "Recycle", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            int n = 0; long freed = 0;
            Work(() =>
            {
                var failed = new List<string>();
                foreach (var sg in picked)
                {
                    bool ok = Native.Recycle(sg.Path) || (sg.IsDir && !Directory.Exists(sg.Path));
                    if (ok) { n++; freed += sg.Size; } else failed.Add(Path.GetFileName(sg.Path));
                }
                return failed.Count == 0 ? null : failed.Count + " couldn't go (open or in use): " + string.Join(", ", failed.Take(4)) + (failed.Count > 4 ? "…" : "");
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
            leftList = new RowList(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "Nothing yet. Files Refill decides not to move show up here with the reason." };
            leftList.Act += OnLeftAct;
            leftList.Menu += (it, pt) => LeftMenu(it);
            leftList.FileKeys += ListFileKeys;
            p.Controls.Add(leftList);
            ViewBtn(p, leftList, "left", p.Width - S(166) - S(12), S(6));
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
                    Title = Path.GetFileName(e.Path), Sub = e.Why + "  ·  in " + FolderOf(e.Path), Right = Glyphs.When(e.When),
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
            var mine = st.Custom.Where(c => (!onlyOn || c.On) && (skip == null || !skip(Kind.Custom, c.Name))).ToList();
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

        // ------------------------------------------------------------ Rules
        void BuildRules()
        {
            var p = NewPage("Rules", "", out rulesSub);
            Btn(p, "Never touch…", p.Width - S(140) - S(12), S(6), S(140), NeverMenu, false, true);
            Btn(p, "Add name rule…", p.Width - S(140) - S(12) - S(158), S(6), S(150), () => EditRule(null, false), false, true);
            Btn(p, "Add website rule…", p.Width - S(140) - S(12) - S(158) - S(178), S(6), S(170), WebsiteMenu, false, true);
            rulesList = new RowList(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "No rules yet. Add one here, or use Move to… in History and pick \"Always\"." };
            rulesList.Act += (it, act) =>
            {
                if (OrganiseRuleAct(it, act)) return;
                if (it.Tag as string == "try-a-name") { TryName(); return; }
                if (it.Tag is string never)
                {
                    if (act == "remove") { st.NeverTouch.Remove(never); Save(); RefreshRules(); }
                    else if (act == "show" && Paths.Exists(never)) ShowInFolder(never);
                    return;
                }
                if (!(it.Tag is Rule r)) return;
                if (act == "remove") { st.Rules.Remove(r); Save(); RefreshRules(); }
                else if (act == "edit" || act == "open") EditRule(r, r.BySite);
            };
            p.Controls.Add(rulesList);
        }

        void RefreshRules()
        {
            var rows = new List<RowItem> { new RowItem { Header = true, Title = "Always do this", Right = st.Rules.Count == 0 ? "" : st.Rules.Count + (st.Rules.Count == 1 ? " rule" : " rules") } };
            rows.AddRange(st.Rules.Select(r => new RowItem
            {
                Tag = r, Glyph = Glyphs.Of(r.Kind == Kind.Custom && st.FindCustom(r.Custom) == null ? Kind.Other : r.Kind),
                Title = r.BySite ? "Files from " + r.Pattern : "Files named like " + r.Pattern,
                Sub = "go to " + RuleTarget(r),
                Buttons = { ("edit", Glyphs.Edit, "Change"), ("remove", Glyphs.Remove, "Remove") },
            }));
            if (st.Rules.Count == 0) rows.Add(new RowItem { Dim = true, Glyph = Glyphs.Rules, Title = "No rules yet", Sub = "Add one above, or use Move to… in History and pick \"Always\"." });
            rows.Add(new RowItem { Tag = "try-a-name", Glyph = Glyphs.Rules, Title = "Try a file name", Sub = "See where Refill would put it, and why", Buttons = { ("try", Glyphs.Show, "Try") } });

            AddOrganiseRows(rows);

            rows.Add(new RowItem { Header = true, Title = "Never touch", Right = st.NeverTouch.Count == 0 ? "" : st.NeverTouch.Count + (st.NeverTouch.Count == 1 ? " item" : " items") });
            foreach (var n in st.NeverTouch)
            {
                bool isPath = n.IndexOf('\\') >= 0;
                var row = new RowItem
                {
                    Tag = n, Glyph = Glyphs.Never,
                    Title = isPath ? Path.GetFileName(n.TrimEnd('\\')) : "Files named like " + n,
                    Sub = isPath ? (Directory.Exists(n) ? "folder" : "file") + " in " + Short(Path.GetDirectoryName(n) ?? n) + ", always left where it is" : "always left where they are",
                };
                if (isPath) row.Buttons.Add(("show", Glyphs.Show, "Show in folder"));
                row.Buttons.Add(("remove", Glyphs.Remove, "Remove"));
                rows.Add(row);
            }
            if (st.NeverTouch.Count == 0) rows.Add(new RowItem { Dim = true, Glyph = Glyphs.Never, Title = "Nothing yet", Sub = "Files, folders or name patterns Refill should always leave where they are." });
            rulesList.SetRows(rows);
            rulesSub.Text = "Your own choices. \"Always do this\" beats Refill's guess; \"Never touch\" beats everything.";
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
            ("aurak.ac.ae", Kind.Documents, null),
        };

        void WebsiteMenu()
        {
            var menu = Menus.Make(s);
            menu.Head("Websites you use", s);
            int n = 0;
            foreach (var pr in SitePresets)
            {
                var p = pr;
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
            var left = CustomType.Suggested.Where(x => st.FindCustom(x.Name) == null).ToList();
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
            using (var d = new DarkInput(c == null ? "New type" : "Change " + c.Name, "Its name, shown on Home and in History. For example osu!, Fonts, Backups.", c?.Name ?? "", "Next", s))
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

        // ------------------------------------------------------------ Stats
        void BuildStats()
        {
            var p = NewPage("Stats", "What Refill has sorted for you.", out _);
            stats = new StatsView(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(stats);
            BuildDrives(p);
        }

        void RefreshStats()
        {
            if (!SetUp) return;
            var all = hist.All.ToList();
            var stCopy = st;
            var dl = dlItems?.ToList();
            StatsData d = null;
            bool drives = !forTest;   // the tests never walk a real drive
            if (drives) LookAtNewDrives();
            System.Threading.Tasks.Task.Run(() =>
            {
                try { d = MakeStats(all, stCopy, dl); if (drives) d.Drives = DriveLines(); } catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ => { FollowedUp(); if (d != null && !stats.IsDisposed) { stats.SetData(d); } }, UiTasks.Here);
        }

        public static StatsData MakeStats(List<MoveRecord> all, Settings st, List<DlItem> dl = null)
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
                try { if (Directory.Exists(dir.Key)) foreach (var f in new DirectoryInfo(dir.Key).EnumerateFiles("*", dir.Any(x => x.k == Kind.Folders) ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)) { size += f.Length; n++; } } catch (Exception hid) { Log.Hidden(hid); }
                d.Space.Add((st.Name(dir.First().k), size, n == 0 ? "empty" : Cleanup.Size(size)));
            }
            foreach (var c in st.Custom.Where(c => c.On))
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
