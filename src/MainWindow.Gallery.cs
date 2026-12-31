using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Gallery's folder view, its toolbar, selection actions, clipboard and drag, and Convert to in the menu
    partial class MainWindow
    {
        GalleryPrefs galleryPrefs;
        GalleryPrefs GPrefs => galleryPrefs ?? (galleryPrefs = GalleryPrefs.Load());
        GalleryCrumbs crumbs;
        Segmented folderSwitch;
        FlatBtn viewBtn;
        readonly Dictionary<string, string> folderAt = new Dictionary<string, string>();   // linked folder id -> the folder being looked at
        string shownDir, tagFilter;
        CancellationTokenSource listing;
        FileSystemWatcher dirWatch;
        System.Windows.Forms.Timer dirSettle;
        public GalleryView GalleryForTest => gallery;
        public GalleryPrefs GalleryPrefsForTest => GPrefs;
        public string GalleryDirForTest => shownDir;

        void BuildGalleryTools(Panel p)
        {
            gallery.TileSize = GPrefs.Tile; gallery.ByMonth = GPrefs.ByMonth; gallery.Natural = GPrefs.Natural;
            gallery.Tags = GPrefs.Tags; gallery.Sharpen();
            gallery.Act += a => { try { GalleryAct(a); } catch (Exception ex) { Log.Crash(ex); } };
            gallery.MayDragMove = files => files.All(f => Ops.MayChange(f, out _));
            crumbs = new GalleryCrumbs(s) { Location = new Point(0, S(116)), Size = new Size(p.Width, S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left };
            crumbs.Go += dir => GoFolder(dir);
            folderSwitch = new Segmented(s, "Folders", "Everything") { Index = GPrefs.Everything ? 1 : 0 };
            folderSwitch.Picked += i => { GPrefs.Everything = i == 1; GPrefs.Save(); gallery.ClearPicked(); gallery.ToTop(); RefreshGallery(); gallery.Focus(); };
            viewBtn = new FlatBtn("View", s) { Height = S(32), Glyph = RowList.ViewGlyph(RowView.Tiles), Drop = true };
            viewBtn.Width = Ux.Wide(viewBtn.Text, viewBtn.Font) + S(66);
            viewBtn.Click += (o, e) => { try { ViewMenu(); } catch (Exception ex) { Log.Crash(ex); } };
            p.Controls.Add(crumbs); p.Controls.Add(folderSwitch); p.Controls.Add(viewBtn);
            p.Resize += (o, e) => LayoutGalleryTools();
            p.VisibleChanged += (o, e) => { if (p.Visible) LayoutGalleryTools(); else StopDirWatch(); };
            LayoutGalleryTools();
        }

        void LayoutGalleryTools()
        {
            var p = crumbs?.Parent;
            if (p == null || viewBtn?.Parent != p) return;   // a zoom or theme rebuild: the old page is going, the new one isn't ready
            int x = p.ClientSize.Width - S(14);
            int y = S(116);
            viewBtn.Location = new Point(x - viewBtn.Width + viewBtn.Inset, S(72));   // at the end of the pills
            // the second row is there only in a linked folder: its path, and Folders or Everything
            bool visit = Visiting;
            bool linked = visit || galleryFilter.StartsWith("link:") && !(st.Linked.FirstOrDefault(l => l.ChipKey == galleryFilter) is LinkedFolder sec && LinkedFolders.Section(st.Linked, sec).Count > 1);
            int top = linked ? S(160) : S(116);
            if (gallery.Top != top) gallery.SetBounds(0, top, gallery.Width, Math.Max(0, p.ClientSize.Height - top));
            folderSwitch.Visible = linked && !visit;
            if (linked && !visit) folderSwitch.Location = new Point(x -= folderSwitch.Width, y);
            crumbs.Top = y;
            crumbs.Width = Math.Max(S(40), x - S(10));
        }

        // ------------------------------------------------------------ folder view
        // A starred folder that isn't linked is opened under "dir:" and its path: walked like a linked one, and only shown.
        // It is never in the list of linked folders, so nothing indexes, sorts or saves it
        const string Visit = "dir:";
        bool Visiting => galleryFilter.StartsWith(Visit);
        string PillNow => Visiting ? "starred" : galleryFilter;   // the pill that is on
        LinkedFolder visited;
        LinkedFolder Opened()
        {
            if (!Visiting) return st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter);
            if (visited?.Id != galleryFilter) visited = new LinkedFolder { Id = galleryFilter, Path = galleryFilter.Substring(Visit.Length), Gallery = false };
            return visited;
        }

        // that folder in the Gallery: in its linked folder's section when there is one that shows folders, else on its own
        internal void OpenFolderHere(string dir)
        {
            if (run != null) return;
            dir = Paths.Full(dir);
            Trip(() =>
            {
                var lf = st.Linked.Where(l => l.Gallery && Paths.Under(dir, l.Path)).OrderByDescending(l => l.Path.Length).FirstOrDefault();
                galleryFilter = lf?.ChipKey ?? Visit + dir;
                if (FolderModeOf() == null) galleryFilter = Visit + dir;
                folderAt[Opened().Id] = dir;
                if (page != PGallery) ShowPage(PGallery);
                RefreshGallery();
            });
            if (!forTest) gallery.Focus();
        }

        LinkedFolder FolderModeOf()
        {
            if (Visiting) return Opened();
            if (!galleryFilter.StartsWith("link:") || GPrefs.Everything) return null;
            var lf = st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter);
            if (lf != null && LinkedFolders.Section(st.Linked, lf).Count > 1) return null;   // several folders: always mixed by date
            // a missing folder (unplugged drive) says why in the flat view; the index knows without asking the drive again
            return lf != null && (!LinkIdx.Known(lf.Id) || LinkIdx.StateOf(lf.Id) == LinkedIndex.State.Watching) ? lf : null;
        }

        // true = the folder view took care of this refresh
        bool ShowFolderView()
        {
            LayoutGalleryTools();
            var lf = FolderModeOf();
            if (lf == null)
            {
                listing?.Cancel(); shownDir = null; StopDirWatch();
                crumbs?.Show(null, null, null);
                return false;
            }
            string dir = folderAt.TryGetValue(lf.Id, out var at) && Paths.Under(at, lf.Path) && Directory.Exists(at) ? at : lf.Path;
            bool fresh = !string.Equals(dir, shownDir, StringComparison.OrdinalIgnoreCase);
            shownDir = dir;
            crumbs.Show(lf.Path, lf.Label, dir);
            listing?.Cancel();
            listing = new CancellationTokenSource();
            var ct = listing.Token;
            bool root = Paths.Same(dir, lf.Path);
            if (fresh)
            {
                gallery.ClearPicked();
                gallery.Empty = "Looking…";
                gallery.SetItems(new GalleryItem[0], GalleryFlow.None);
                gallery.ToTop();
                gallerySub.Text = "In " + Short(dir);
            }
            if (fresh || dirWatch == null) WatchDir(dir);   // also after coming back to the page
            if (forTest)
            {
                try { ShowListing(FolderListing.Folder(dir, ct), null, root); if (root) ShowListing(FolderListing.Folder(dir, ct), FolderListing.Recent(dir, FolderListing.RecentShown, ct), true); }
                catch (OperationCanceledException) { }   // the index called for a newer listing meanwhile
                return true;
            }
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                List<GalleryItem> here = null; string problem = null;
                try { here = FolderListing.Folder(dir, ct); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Log.Write("gallery folder: " + ex.Message); problem = "Windows wouldn't open this folder."; }
                void Post(Action a) => Task.Factory.StartNew(() => { if (!IsDisposed && !ct.IsCancellationRequested) a(); }, CancellationToken.None, TaskCreationOptions.None, ui);
                if (here == null) { Post(() => { gallery.Empty = problem; gallery.SetItems(new GalleryItem[0]); }); return; }
                var files = here;
                // a refresh of the same folder keeps the Recent row until the new one is ready
                if (fresh || !root) Post(() => ShowListing(files, null, root));
                if (root && files.Any(x => x.Folder))
                    try { var recent = FolderListing.Recent(dir, FolderListing.RecentShown, ct); Post(() => ShowListing(files, recent, true)); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Log.Write("gallery recent: " + ex.Message); }
                else if (root) Post(() => ShowListing(files, null, root));
            });
            return true;
        }

        void ShowListing(List<GalleryItem> here, List<GalleryItem> recent, bool root)
        {
            int folders = here.Count(x => x.Folder), files = here.Count - folders;
            var list = new List<GalleryItem>();
            var keep = TagKeep(here);
            if (recent != null && folders > 0 && tagFilter == null)
                foreach (var r in recent) { r.Section = "Recent"; list.Add(r); }
            foreach (var it in keep) { it.Section = folders > 0 ? (it.Folder ? "Folders" : "Files") : ""; list.Add(it); }
            gallery.Empty = tagFilter != null ? "Nothing here has that tag." : "This folder is empty.";
            gallery.SetItems(list, GalleryFlow.None);
            gallerySub.Text = (folders > 0 ? folders + (folders == 1 ? " folder, " : " folders, ") : "") + files + (files == 1 ? " file" : " files") + " · in " + Short(shownDir) + " · click to look, Enter to open, right-click for more";
        }

        IEnumerable<GalleryItem> TagKeep(IEnumerable<GalleryItem> items) =>
            tagFilter == null ? items : items.Where(i => GPrefs.Tags.TryGetValue(i.Path, out var t) && t == tagFilter);

        void GoFolder(string dir)
        {
            var lf = Opened();
            if (lf == null || !Paths.Under(dir, lf.Path)) { if (Directory.Exists(dir)) OpenFolderHere(dir); return; }
            Trip(() => { folderAt[lf.Id] = Paths.Full(dir); RefreshGallery(); });
            gallery.Focus();
        }

        void GoUp()
        {
            var lf = FolderModeOf();
            if (lf == null || shownDir == null || Paths.Same(shownDir, lf.Path)) return;
            string was = shownDir;
            GoFolder(Path.GetDirectoryName(shownDir));
            if (forTest) gallery.Pick(was);
        }

        // only the folder on screen is watched, and only while the Gallery shows it
        void WatchDir(string dir)
        {
            StopDirWatch();
            if (forTest) return;
            try
            {
                if (dirSettle == null)
                {
                    dirSettle = new System.Windows.Forms.Timer { Interval = 700 };
                    dirSettle.Tick += (o, e) => { dirSettle.Stop(); if (page == PGallery && shownDir != null) RefreshGallery(); };
                }
                var w = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size };
                FileSystemEventHandler h = (o, e) => { try { BeginInvoke((Action)(() => { dirSettle.Stop(); dirSettle.Start(); })); } catch (Exception hid) { Log.Hidden(hid); } };
                w.Created += h; w.Deleted += h; w.Changed += h; w.Renamed += (o, e) => h(o, e);
                w.EnableRaisingEvents = true;
                dirWatch = w;
            }
            catch (Exception ex) { Log.Write("gallery watch: " + ex.Message); }
        }

        void StopDirWatch()
        {
            dirSettle?.Stop();
            var w = dirWatch; dirWatch = null;
            if (w != null) try { w.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // one view for the whole Gallery, whichever pill is open (settings.ini: views=gallery:list|...)
        const string ViewPage = "gallery";
        public void SetGalleryView(RowView v)
        {
            st.Views = ListViews.Set(st.Views, ViewPage, v); Save();
            ShowGalleryView(); gallery.Focus();
        }
        void ShowGalleryView()
        {
            gallery.View = ListViews.Get(st, ViewPage);
            if (viewBtn == null) return;
            viewBtn.AccessibleName = ViewText(gallery.View);
            Hints.Set(navTip, viewBtn, "Size, layout, months and tags");
            viewBtn.Invalidate(); LayoutGalleryTools();
        }

        // ------------------------------------------------------------ toolbar menu
        public ToolStripDropDown ViewMenuForTest() => BuildViewMenu();
        void ViewMenu() => BuildViewMenu().PopAt(viewBtn.PointToScreen(new Point(viewBtn.Width - viewBtn.Inset, viewBtn.Height + S(6))));
        ToolStripDropDown BuildViewMenu()
        {
            var m = Menus.Make(s);
            if (gallery.View == RowView.Icons)   // the slider sizes the cards, live, with the menu open
            {
                const float least = GalleryPrefs.MinTile, span = GalleryPrefs.MaxTile - GalleryPrefs.MinTile;
                KeepSize();
                sizeSlide = m.Slide("Size", (gallery.TileSize - least) / span, s, v => gallery.TileSize = (int)Math.Round(least + v * span), v => { GPrefs.Tile = gallery.TileSize; GPrefs.Save(); gallery.Sharpen(); });
                m.Sep(s);
            }
            foreach (var v in ListViews.All) { var vv = v; m.Item(RowList.ViewName(v), () => SetGalleryView(vv), s, gallery.View == v).ImageKey = RowList.ViewGlyph(v); }
            m.Sep(s);
            if (gallery.Flow == GalleryFlow.None) m.Item("Group by month", () => { gallery.ByMonth = GPrefs.ByMonth = !gallery.ByMonth; GPrefs.Save(); }, s, gallery.ByMonth);
            if (gallery.View == RowView.Icons && gallery.Flow == GalleryFlow.None) m.Item("Natural photo shapes", () => { gallery.Natural = GPrefs.Natural = !gallery.Natural; GPrefs.Save(); }, s, gallery.Natural);
            m.Sep(s);
            m.Head("Show by tag", s);
            m.Item("Everything", () => { tagFilter = null; RefreshGallery(); }, s, tagFilter == null);
            foreach (var c in GalleryPrefs.Colours.Where(c => GPrefs.Tags.Values.Contains(c)))
            {
                var colour = c;
                m.Item(Cap(colour), () => { tagFilter = colour; RefreshGallery(); }, s, tagFilter == colour);
            }
            m.Sep(s);
            m.Item("Paste here (Ctrl+V)", () => GalleryAct("paste"), s);
            if (Ops.LastBatch() != null) m.Item("Undo (Ctrl+Z)", () => GalleryAct("undo"), s);
            if (Ops.LastUndone != null) m.Item("Redo (Ctrl+Y)", () => GalleryAct("redo"), s);
            return m;
        }

        // Ctrl + wheel over the cards: the same size the slider sets, saved once when the wheel rests
        SliderStrip sizeSlide; System.Windows.Forms.Timer sizeKeep; float sizeAt;
        void SizeByWheel(int delta)
        {
            if (sizeKeep == null) { sizeKeep = new System.Windows.Forms.Timer { Interval = 350 }; sizeKeep.Tick += (o, e) => { try { KeepSize(); } catch (Exception ex) { Log.Crash(ex); } }; }
            if (!sizeKeep.Enabled) sizeAt = gallery.TileSize;
            sizeAt = Math.Max(GalleryPrefs.MinTile, Math.Min(GalleryPrefs.MaxTile, sizeAt + delta * 16f / 120));   // a touchpad's small steps add up
            gallery.TileSize = (int)Math.Round(sizeAt);
            if (sizeSlide != null) KitMenu.Current?.Follow(sizeSlide, (sizeAt - GalleryPrefs.MinTile) / (GalleryPrefs.MaxTile - GalleryPrefs.MinTile));
            sizeKeep.Stop(); sizeKeep.Start();
        }
        void KeepSize()
        {
            if (sizeKeep == null || !sizeKeep.Enabled) return;
            sizeKeep.Stop(); GPrefs.Tile = gallery.TileSize; GPrefs.Save(); gallery.Sharpen();
        }
        public void KeepSizeForTest() => KeepSize();

        static string Cap(string w) => string.IsNullOrEmpty(w) ? "" : char.ToUpperInvariant(w[0]) + w.Substring(1);

        void TagSub(ToolStripDropDown m, List<string> paths)
        {
            var tags = m.Sub("Tag", s).DropDown;
            foreach (var c in GalleryPrefs.Colours) { var colour = c; tags.Item(Cap(colour), () => { GPrefs.Tag(paths, colour); gallery.Invalidate(); }, s); }
            tags.Item("No tag", () => { GPrefs.Tag(paths, null); RefreshGallery(); }, s);
        }

        // ------------------------------------------------------------ what the keys and menus do
        void Say(string text) { if (forTest) { GallerySaidForTest = text; return; } if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); } banner.Say(text, 3500); }
        public string GallerySaidForTest;

        static List<string> PathsOf(IEnumerable<GalleryItem> items) => items.Where(i => !i.Gone && i.Pile == null).Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public void GalleryActForTest(string act) => GalleryAct(act);
        void GalleryAct(string act)
        {
            var picked = gallery.Chosen(act == "look");
            var paths = PathsOf(picked);
            switch (act)
            {
                case "up": GoUp(); break;
                case "open": if (picked.Count == 1) GalleryOpen(picked[0].Path); else foreach (var p in paths.Take(8)) if (File.Exists(p) && !GalleryItem.IsProgram(p)) OpenPath(p); break;
                case "look": Look(picked); break;
                case "copy": if (paths.Count > 0 && FileActions.ToClipboard(paths, false)) { gallery.SetCut(null); Say("Copied " + Many(paths.Count)); } break;
                case "cut": Cut(paths); break;
                case "paste": Paste(); break;
                case "undo": UndoJob(); break;
                case "redo": RedoJob(); break;
                case "delete": RecycleMany(paths); break;
                case "rename": if (paths.Count == 1) GalleryRename(paths[0]); else if (paths.Count > 1 && MayAll(paths, out var no)) BulkRenameBox(paths); break;
            }
        }

        static string Many(int n) => n == 1 ? "1 item" : n + " items";

        // may all of these be renamed, moved or recycled? Says why not.
        bool MayAll(List<string> paths, out string why)
        {
            why = null;
            foreach (var p in paths) if (!Ops.MayChange(p, out why)) { Say(why); return false; }
            return true;
        }

        void Cut(List<string> paths)
        {
            if (paths.Count == 0) return;
            if (!MayAll(paths, out _)) return;
            if (FileActions.ToClipboard(paths, true)) { gallery.SetCut(paths); Say("Cut " + Many(paths.Count) + ". Paste moves them."); }
        }

        // where a paste lands, by what is on screen
        string PasteDir(bool files, bool picture)
        {
            if (Visiting) return shownDir ?? Opened().Path;
            if (galleryFilter.StartsWith("link:")) return shownDir ?? st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter)?.Path;
            switch (galleryFilter)
            {
                case "images": return st.TargetDir(Kind.Images);
                case "logos": return st.TargetDir(Kind.Logos);
                case "pfps": return st.TargetDir(Kind.PFPs);
                case "videos": return st.TargetDir(Kind.Videos);
                case "audio": return st.TargetDir(Kind.Audio);
                case "pour": return null;
                case "documents": return st.TargetDir(Kind.Documents);
                case "archives": return st.TargetDir(Kind.Archives);
                case "installers": return st.TargetDir(Kind.Installers);
                case "downloads": return st.DownloadDir;
                default: return picture && !files ? st.TargetDir(Kind.Images) : st.DownloadDir;
            }
        }

        public IDataObject GalleryClipboardForTest;
        void Paste()
        {
            IDataObject data;
            try { data = forTest ? GalleryClipboardForTest : Clipboard.GetDataObject(); } catch (Exception ex) { Log.Crash(ex); Say("Couldn't read the clipboard."); return; }
            if (data == null) return;
            var files = FileActions.FilesOn(data);
            bool picture = files.Count == 0 && data.GetDataPresent(DataFormats.Bitmap);
            string dir = PasteDir(files.Count > 0, picture);
            if (dir == null) { Say("You can't paste into this view."); return; }
            if (!Ops.MayPutInto(dir, out var why)) { Say(why); return; }
            if (files.Count > 0) { Transfer(files, dir, FileActions.IsCut(data), true); return; }
            try
            {
                string made = null;
                if (picture) { using (var img = data.GetData(DataFormats.Bitmap) as Image) if (img != null) made = FileActions.SavePicture(img, dir); }
                else if (data.GetData(DataFormats.UnicodeText) is string text && text.Trim().Length > 0) made = FileActions.SaveText(text, dir);
                if (made == null) { Say("There's nothing to paste."); return; }
                Ops.Created(new[] { made });
                Say("Saved " + Path.GetFileName(made) + " in " + Short(dir));
                RefreshGallery(); gallery.Want(made);   // the new file is the picked one
            }
            catch (Exception ex) { Log.Crash(ex); DarkDialog.Tell(this, "Couldn't paste it", ex.Message, s); }
        }

        // a copy, or a move to another drive, needs room there: said before it starts, not half way. Counting a big folder takes
        // a while, so this belongs in the job, never on the window's thread; Cancel stops the counting too.
        static string NoRoom(List<string> files, string dir, bool move, OpControl c)
        {
            try
            {
                long need = files.Where(f => !move || !Mover.SameVolume(f, dir)).Sum(f => File.Exists(f) ? new FileInfo(f).Length : Directory.Exists(f) ? FileOps.Tree(f).TakeWhile(x => !c.Cancelled).Sum(x => new FileInfo(x).Length) : 0);
                if (need == 0 || c.Cancelled) return null;
                long free = Native.FreeBytes(dir);
                return free < 0 || need <= free ? null : "This needs " + Fmt.Bytes(need) + ", and there is " + Fmt.Bytes(free) + " free there. Nothing was " + (move ? "moved." : "copied.");
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }

        // copy or move files into a folder: asks about taken names, never writes over anything, Ctrl+Z puts it back
        void Transfer(List<string> files, string dir, bool move, bool fromClipboard)
        {
            if (move && !files.All(f => Ops.MayChange(f, out _))) move = false;   // never-touch and protected files are copied, never moved
            var taken = FileActions.Taken(files, dir);
            if (taken.Count > 0 && !forTest)
                using (var d = new DarkConfirm(taken.Count == 1 ? "That name is taken" : taken.Count + " names are taken",
                    string.Join("\n", taken.Take(5).Select(Path.GetFileName)) + (taken.Count > 5 ? "\nand " + (taken.Count - 5) + " more" : "") + "\n\nKeep both gives the new one a number. Nothing is replaced.", "Keep both", s, "Skip"))
                    if (d.ShowDialog(this) != DialogResult.OK) files = files.Except(taken).ToList();
            if (files.Count == 0) return;
            string tight = null;
            Action<OpResult> finish = r =>
            {
                if (tight != null) { if (forTest) Say(tight); else DarkDialog.Tell(this, "Not enough room", tight, s); return; }
                foreach (var m in engine.Hist.Everything.Where(x => x.Batch == r.Batch && x.Op.Length == 0 && x.State == MoveState.Done)) GPrefs.Followed(m.From, m.To);
                if (move && fromClipboard && r.Paths.Count > 0 && !forTest) try { Clipboard.Clear(); } catch (Exception hid) { Log.Hidden(hid); }
                gallery.SetCut(null); BigChanged();
                if (!r.Ok && !forTest) DarkDialog.Tell(this, move ? "Some couldn't be moved" : "Some couldn't be copied", string.Join("\n", r.Errors.Distinct().Take(5)), s);
                else if (r.Paths.Count > 0) Say((move ? "Moved " : "Copied ") + Many(r.Paths.Count) + " to " + Path.GetFileName(dir.TrimEnd('\\', '/')) + ". Ctrl+Z undoes it.");
            };
            var into = dir; var list = files; bool moving = move;
            FileJobHere(moving ? "Move" : "Copy", c =>
            {
                tight = NoRoom(list, into, moving, c);
                return tight != null ? new OpResult() : moving ? Ops.Move(list, into, c) : Ops.Copy(list, into, c);
            }, finish);
        }

        // the window's file job (off the UI thread, Pause and Cancel for big ones); at once in tests
        void FileJobHere(string title, Func<OpControl, OpResult> job, Action<OpResult> done)
        {
            if (forTest) { done(job(new OpControl())); RefreshGallery(); return; }
            FileJob(title, job, done);
        }

        // the Delete key and quick look's Delete
        void RecycleMany(List<string> paths)
        {
            paths = paths.Where(Paths.Exists).ToList();
            if (paths.Count > 0) DeleteFilesAsk(paths, r => gallery.ClearPicked());
        }

        void GalleryRename(string path)
        {
            if (!Ops.MayChange(path, out var why)) { Say(why); return; }
            RenamePath(path, null, r => { if (r == null) return; GPrefs.Followed(r.From, r.To); RefreshGallery(); gallery.Pick(r.To); Say("Renamed. Ctrl+Z undoes it."); });
        }

        void MoveMany(List<string> paths)
        {
            string here = Path.GetDirectoryName(paths[0]);
            string f = FolderPicker.Pick(this, paths.Count == 1 ? "Move " + Path.GetFileName(paths[0]) + " to" : "Move " + paths.Count + " to", here);
            if (f == null) return;
            if (!Ops.MayPutInto(f, out var why)) { DarkDialog.Tell(this, "Can't move it there", why, s); return; }
            Transfer(paths, f, true, false);
        }

        // ------------------------------------------------------------ quick look
        public QuickLookRequest LookForTest;
        void Look(List<GalleryItem> picked)
        {
            if (picked.Count == 1 && picked[0].Pile != null) { PickPill(picked[0].Pile); return; }
            if (picked.Count == 1 && picked[0].Folder) { GoFolder(picked[0].Path); return; }
            var files = picked.Where(i => !i.Folder && !i.Gone && File.Exists(i.Path)).ToList();
            if (files.Count == 0) return;
            int index = 0; bool compare = files.Count == 2;
            if (files.Count == 1)
            {
                // one file: the arrows walk through everything on screen
                var one = files[0].Path;
                files = gallery.Shown.Where(i => !i.Folder && !i.Gone && !i.Twice).ToList();
                index = files.FindIndex(i => string.Equals(i.Path, one, StringComparison.OrdinalIgnoreCase));
                if (index < 0) { files = picked.Where(i => !i.Folder).ToList(); index = 0; }
            }
            var req = NewLook();
            req.Index = index; req.Compare = compare; req.Thumb = gallery.ThumbCopy;
            req.Files.AddRange(files.Select(f => f.Path));
            StartLook(req, false);
        }

        QuickLookView look;
        public bool LookOpensForTest;
        public QuickLookView LookViewForTest => look;
        public void OpenLookForTest(QuickLookRequest r) => OpenLook(r);

        void OpenLook(QuickLookRequest req)
        {
            ClosePlayer(); CloseLook(false, req);
            if (req.Host == null) req.Host = this;
            look = new QuickLookView(req, st.Cv, s, (verb, arg, path) => BeginInvoke((Action)(() => { try { LookDid(verb, arg, path); } catch (Exception ex) { Log.Crash(ex); } })))
            { Bounds = Body, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            var mine = look;
            // taken down after the click or key that closed it has run its course
            look.Closed += () => { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { if (look == mine) CloseLook(); })); };
            Controls.Add(look);
            look.BringToFront(); Invalidate();
            look.Open();
        }

        // it lets go of its file here; the Gallery is left on the file that was looked at last
        void CloseLook(bool back = true, QuickLookRequest next = null)
        {
            var l = look; look = null;
            if (l == null) return;
            if (l.Request != next) l.Request.EndEdit();   // built again at a new size, an edit goes on
            string at = l.Request.Compare ? null : l.Current;
            Controls.Remove(l);
            l.Dispose(); Invalidate();
            if (!back) return;
            if (l.Request.Back != null) { l.Request.Back(at ?? l.Request.Files[0]); return; }
            if (gallery == null || gallery.IsDisposed) return;
            if (at != null) gallery.LookedAt(at);
            gallery.Focus();
        }

        // what was asked for inside quick look, done here where Undo, History and the converter are
        void LookDid(string verb, string arg, string path)
        {
            if (!File.Exists(path)) { RefreshGallery(); return; }
            Activate();
            if (verb == "rename") GalleryRename(path);
            else if (verb == "move") { if (MayAll(new List<string> { path }, out _)) MoveMany(new List<string> { path }); }
            else if (verb == "delete") RecycleMany(new List<string> { path });
            else if (verb == "convert") ConvertHere(new List<string> { path }, arg);
            else if (verb == "open") GalleryOpen(path);
        }

        // ------------------------------------------------------------ Convert to, in the menu
        static List<string> CommonTargets(IList<string> files)
        {
            List<string> common = null;
            foreach (var f in files)
            {
                var t = Formats.Ordered(Formats.Ext(f));
                common = common == null ? t : common.Where(t.Contains).ToList();
            }
            return common ?? new List<string>();
        }

        // stays on the Gallery; the queue and its progress are on the Convert page
        void ConvertHere(List<string> files, string target)
        {
            if (!st.Cv.On) return;
            var jobs = new List<ConvertJob>();
            foreach (var f in files.Where(File.Exists))
            {
                ConvertJob had; lock (cvJobs) had = cvJobs.FirstOrDefault(j => !j.Done && !j.Running && string.Equals(j.Src, f, StringComparison.OrdinalIgnoreCase));
                if (had != null) { jobs.Add(had); continue; }
                var job = new ConvertJob { Src = f, Status = "Waiting" };
                lock (cvJobs) cvJobs.Add(job);
                jobs.Add(job);
            }
            if (jobs.Count == 0) return;
            StartConvert(jobs, target, null);
            Say("Converting " + (jobs.Count == 1 ? Path.GetFileName(jobs[0].Src) : jobs.Count + " files") + ". The new file lands beside it, and Convert shows progress.");
        }

        void PhotosToPdf(List<string> pictures)
        {
            var ordered = pictures.ToList();
            ordered.Sort((a, b) => FolderListing.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
            string dir = Path.GetDirectoryName(ordered[0]);
            string output = Converter.Unique(Path.Combine(dir, "Photos " + DateTime.Now.ToString("yyyy-MM-dd")), ".pdf");
            Say("Making one PDF from " + ordered.Count + " photos…");
            var ui = UiTasks.Here;
            var task = Task.Run(() => PdfTools.Pictures(ordered, output));
            Action<Task<string>> finish = t =>
            {
                if (t.IsFaulted)
                {
                    try { if (File.Exists(output)) File.Delete(output); } catch (Exception hid) { Log.Hidden(hid); }   // our own half-made file
                    DarkDialog.Tell(this, "Couldn't make the PDF", t.Exception.GetBaseException().Message, s);
                    return;
                }
                Ops.Created(new[] { output });
                RefreshGallery();
                Say("Made " + Path.GetFileName(output));
            };
            if (forTest) { try { task.Wait(); } catch (AggregateException) { } finish(task); }
            else task.ContinueWith(finish, ui);
        }

        // ------------------------------------------------------------ menus
        // several selected, a folder, or empty space. Null: one file, which the usual menu handles.
        ToolStripDropDown GalleryMenuMore(GalleryItem it)
        {
            var chosen = it == null ? new List<GalleryItem>() : gallery.Picked;
            if (it != null && chosen.Count < 2 && !it.Folder) return null;
            var m = Menus.Make(s);
            if (it == null)
            {
                m.Item("Paste", () => GalleryAct("paste"), s);
                m.Item("Select all", () => gallery.PickAll(), s);
                if (shownDir != null) { var d = shownDir; m.Item("Open in File Explorer", () => OpenPath(d), s); m.StarItem(new[] { d }, s); }
                if (Ops.LastBatch() != null) m.Item("Undo", () => GalleryAct("undo"), s);
                // the same as on the pill itself. Inside one of its folders it says which one goes
                var lf = st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter);
                if (lf != null)
                {
                    m.Sep(s);
                    bool inside = shownDir != null && !Paths.Same(shownDir, lf.Path);
                    m.Item(inside ? "Remove " + lf.Label + " from Gallery" : "Remove from Gallery", () => RemoveFromGallery(lf), s);
                }
                return m;
            }
            var paths = chosen.Count >= 2 ? PathsOf(chosen) : new List<string> { it.Path };
            if (paths.Count == 0) { Menus.Free(m); return null; }   // every picked one is missing
            bool files = chosen.All(x => !x.Folder) && !it.Folder;
            m.Head(paths.Count > 1 ? paths.Count + " selected" : Path.GetFileName(paths[0]), s);
            IconsFor(m, paths,
                open: paths.Count == 1 ? () => GoFolder(paths[0]) : (Action)(() => GalleryAct("open")),
                copy: () => GalleryAct("copy"), cut: () => GalleryAct("cut"),
                rename: () => { if (paths.Count == 1) GalleryRename(paths[0]); else BulkRenameBox(paths); });
            if (paths.Count == 1) m.Item("Open in File Explorer", () => OpenPath(paths[0]), s);
            else if (files) m.Item(paths.Count == 2 ? "Compare side by side" : "Quick look", () => GalleryAct("look"), s);
            if (files) ConvertToSub(m, paths);
            MoveSub(m, paths, new List<(string, Action)>());
            m.StarItem(paths, s);
            m.SendToPhone(paths, s);
            var rest = m.Sub("More", s).DropDown;
            rest.Item(paths.Count == 1 ? "Copy path" : "Copy paths", () => CopyText(string.Join(Environment.NewLine, paths)), s);
            TagSub(rest, paths);
            rest.Item("Put on the Shelf", () => ShelveFiles(paths), s);
            return m;
        }

        // parked for later (only the path is remembered); the watcher shows the Shelf
        void ShelveFiles(List<string> paths) { ShelfStore.Add(paths); ShelfStore.Show(); }

        // ------------------------------------------------------------ drag onto the Gallery
        // false: not the Gallery's business (the window's usual drop rules apply)
        bool GalleryDragEffect(DragEventArgs e, out DragDropEffects effect, out string target)
        {
            effect = DragDropEffects.None; target = null;
            if (!SetUp || page != PGallery || gallery == null) return false;
            var files = FileActions.FilesOn(e.Data);
            if (files.Count == 0) return false;
            var over = gallery.PointToClient(new Point(e.X, e.Y));
            var tile = gallery.ClientRectangle.Contains(over) ? gallery.FolderAt(over) : null;
            string crumb = crumbs != null && crumbs.Visible ? crumbs.At(crumbs.PointToClient(new Point(e.X, e.Y))) : null;
            target = tile?.Path ?? crumb ?? (FolderModeOf() != null && gallery.ClientRectangle.Contains(over) ? shownDir : null);
            string on = tile?.Path;
            if (gallery.DropOn != on) { gallery.DropOn = on; gallery.Invalidate(); }
            // our own drag never goes on to be "sorted" as if it were new
            if (target == null) return FileActions.Dragging != null;
            if (!Ops.MayPutInto(target, out _)) return true;
            effect = FileActions.EffectFor(files, e.AllowedEffect, e.KeyState, target);
            if (effect == DragDropEffects.Move && !files.All(f => Ops.MayChange(f, out _)))
                effect = e.AllowedEffect & DragDropEffects.Copy;
            return true;
        }

        bool GalleryDrop(DragEventArgs e)
        {
            if (!GalleryDragEffect(e, out var effect, out var target)) return false;
            if (gallery.DropOn != null) { gallery.DropOn = null; gallery.Invalidate(); }
            // None back to the source: Refill does the move itself, so the source must not delete anything
            e.Effect = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
            if (effect == DragDropEffects.None || target == null) return true;
            var files = FileActions.FilesOn(e.Data);
            bool move = effect == DragDropEffects.Move;
            if (forTest) Transfer(files, target, move, false);
            else BeginInvoke((Action)(() => Transfer(files, target, move, false)));
            return true;
        }
    }
}
