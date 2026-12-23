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
        Slider tileSlider;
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
            gallery.MayDragMove = files => files.All(f => FileActions.CanChange(st, engine.Protected, f, out _));
            crumbs = new GalleryCrumbs(s) { Location = new Point(0, S(116)), Size = new Size(p.Width, S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left };
            crumbs.Go += dir => GoFolder(dir);
            folderSwitch = new Segmented(s, "Folders", "Everything") { Index = GPrefs.Everything ? 1 : 0 };
            folderSwitch.Picked += i => { GPrefs.Everything = i == 1; GPrefs.Save(); gallery.ClearPicked(); gallery.ToTop(); RefreshGallery(); gallery.Focus(); };
            tileSlider = new Slider(s, (GPrefs.Tile - GalleryPrefs.MinTile) / (float)(GalleryPrefs.MaxTile - GalleryPrefs.MinTile)) { Size = new Size(S(130), S(32)) };
            tileSlider.Moved += v => gallery.TileSize = GalleryPrefs.MinTile + (int)Math.Round(v * (GalleryPrefs.MaxTile - GalleryPrefs.MinTile));
            tileSlider.Set += v => { GPrefs.Tile = gallery.TileSize; GPrefs.Save(); gallery.Sharpen(); };
            viewBtn = new FlatBtn("View", s) { Width = S(84) };
            viewBtn.Click += (o, e) => { try { ViewMenu(); } catch (Exception ex) { Log.Crash(ex); } };
            p.Controls.Add(crumbs); p.Controls.Add(folderSwitch); p.Controls.Add(tileSlider); p.Controls.Add(viewBtn);
            p.Resize += (o, e) => LayoutGalleryTools();
            p.VisibleChanged += (o, e) => { if (p.Visible) LayoutGalleryTools(); else StopDirWatch(); };
            LayoutGalleryTools();
        }

        void LayoutGalleryTools()
        {
            var p = crumbs?.Parent;
            if (p == null || viewBtn?.Parent != p) return;   // a zoom or theme rebuild: the old page is going, the new one isn't ready
            int x = p.ClientSize.Width - S(14);
            viewBtn.Location = new Point(x -= viewBtn.Width, S(116) + (S(36) - viewBtn.Height) / 2);
            tileSlider.Location = new Point(x -= tileSlider.Width + S(4), S(118));
            bool linked = galleryFilter.StartsWith("link:");
            folderSwitch.Visible = linked;
            if (linked) folderSwitch.Location = new Point(x -= folderSwitch.Width + S(8), S(116));
            crumbs.Width = Math.Max(S(40), x - S(10));
        }

        // ------------------------------------------------------------ folder view
        LinkedFolder FolderModeOf()
        {
            if (!galleryFilter.StartsWith("link:") || GPrefs.Everything) return null;
            var lf = st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter);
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
                gallery.SetItems(new GalleryItem[0]);
                gallery.ToTop();
                gallerySub.Text = "In " + Short(dir);
            }
            if (fresh || dirWatch == null) WatchDir(dir);   // also after coming back to the page
            if (forTest) { ShowListing(FolderListing.Folder(dir, ct), null, root); if (root) ShowListing(FolderListing.Folder(dir, ct), FolderListing.Recent(dir, FolderListing.RecentShown, ct), true); return true; }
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
            gallery.SetItems(list);
            gallerySub.Text = (folders > 0 ? folders + (folders == 1 ? " folder, " : " folders, ") : "") + files + (files == 1 ? " file" : " files") + "  ·  in " + Short(shownDir) + "  ·  click to open, Space to look, right-click for more";
        }

        IEnumerable<GalleryItem> TagKeep(IEnumerable<GalleryItem> items) =>
            tagFilter == null ? items : items.Where(i => GPrefs.Tags.TryGetValue(i.Path, out var t) && t == tagFilter);

        void GoFolder(string dir)
        {
            var lf = st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter);
            if (lf == null || !Paths.Under(dir, lf.Path)) return;
            folderAt[lf.Id] = Paths.Full(dir);
            RefreshGallery();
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

        // ------------------------------------------------------------ toolbar menu
        void ViewMenu()
        {
            var m = Menus.Make(s);
            m.Item((gallery.ByMonth ? "✓  " : "") + "Group by month", () => { gallery.ByMonth = GPrefs.ByMonth = !gallery.ByMonth; GPrefs.Save(); }, s);
            m.Item((gallery.Natural ? "✓  " : "") + "Natural photo shapes", () => { gallery.Natural = GPrefs.Natural = !gallery.Natural; GPrefs.Save(); }, s);
            m.Sep(s);
            m.Head("Show by tag", s);
            m.Item((tagFilter == null ? "✓  " : "") + "Everything", () => { tagFilter = null; RefreshGallery(); }, s);
            foreach (var c in GalleryPrefs.Colours.Where(c => GPrefs.Tags.Values.Contains(c)))
            {
                var colour = c;
                m.Item((tagFilter == colour ? "✓  " : "") + Cap(colour), () => { tagFilter = colour; RefreshGallery(); }, s);
            }
            m.Sep(s);
            m.Item("Paste here (Ctrl+V)", () => GalleryAct("paste"), s);
            if (FileActions.CanUndo) m.Item("Undo (Ctrl+Z)", () => GalleryAct("undo"), s);
            m.Pop();
        }

        static string Cap(string w) => char.ToUpperInvariant(w[0]) + w.Substring(1);

        void TagMenu(List<string> paths, Point at)
        {
            var m = Menus.Make(s);
            m.Head("Tag", s);
            foreach (var c in GalleryPrefs.Colours) { var colour = c; m.Item(Cap(colour), () => { GPrefs.Tag(paths, colour); gallery.Invalidate(); }, s); }
            m.Item("No tag", () => { GPrefs.Tag(paths, null); RefreshGallery(); }, s);
            m.PopAt(at);
        }

        // ------------------------------------------------------------ what the keys and menus do
        void Say(string text) { if (forTest) { GallerySaidForTest = text; return; } if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); } banner.Say(text, 3500); }
        public string GallerySaidForTest;

        static List<string> PathsOf(IEnumerable<GalleryItem> items) => items.Where(i => !i.Gone).Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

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
                case "undo": UndoFiles(); break;
                case "delete": RecycleMany(paths); break;
                case "rename": if (paths.Count == 1) GalleryRename(paths[0]); break;
            }
        }

        static string Many(int n) => n == 1 ? "1 item" : n + " items";

        void Cut(List<string> paths)
        {
            if (paths.Count == 0) return;
            foreach (var p in paths) if (!FileActions.CanChange(st, engine.Protected, p, out var why)) { Say(why); return; }
            if (FileActions.ToClipboard(paths, true)) { gallery.SetCut(paths); Say("Cut " + Many(paths.Count) + ". Paste moves them."); }
        }

        // where a paste lands, by what is on screen
        string PasteDir(bool files, bool picture)
        {
            if (galleryFilter.StartsWith("link:")) return shownDir ?? st.Linked.FirstOrDefault(x => x.ChipKey == galleryFilter)?.Path;
            switch (galleryFilter)
            {
                case "images": return st.TargetDir(Kind.Images);
                case "logos": return st.TargetDir(Kind.Logos);
                case "pfps": return st.TargetDir(Kind.PFPs);
                case "videos": return st.TargetDir(Kind.Videos);
                case "audio": return st.TargetDir(Kind.Audio);
                case "pour": return null;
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
            if (!FileActions.CanAdd(st, engine.Protected, dir, out var why)) { Say(why); return; }
            if (files.Count > 0) { Transfer(files, dir, FileActions.IsCut(data), true); return; }
            try
            {
                string made = null;
                if (picture) { using (var img = data.GetData(DataFormats.Bitmap) as Image) if (img != null) made = FileActions.SavePicture(img, dir); }
                else if (data.GetData(DataFormats.UnicodeText) is string text && text.Trim().Length > 0) made = FileActions.SaveText(text, dir);
                if (made == null) { Say("There's nothing to paste."); return; }
                Say("Saved " + Path.GetFileName(made) + " in " + Short(dir));
                RefreshGallery();
            }
            catch (Exception ex) { Log.Crash(ex); DarkDialog.Tell(this, "Couldn't paste it", ex.Message, s); }
        }

        // copy or move files into a folder: asks about taken names, never writes over anything, Ctrl+Z puts it back
        void Transfer(List<string> files, string dir, bool move, bool fromClipboard)
        {
            if (move && !files.All(f => FileActions.CanChange(st, engine.Protected, f, out _))) move = false;   // look-only files are copied, never moved
            bool skip = false;
            var taken = FileActions.Clashes(files, dir);
            if (taken.Count > 0 && !forTest)
                using (var d = new DarkConfirm(taken.Count == 1 ? "That name is taken" : taken.Count + " names are taken",
                    string.Join("\n", taken.Take(5)) + (taken.Count > 5 ? "\nand " + (taken.Count - 5) + " more" : "") + "\n\nKeep both gives the new one a number. Nothing is replaced.", "Keep both", s, "Skip"))
                    skip = d.ShowDialog(this) != DialogResult.OK;
            FileActions.Done done = null;
            Action finish = () =>
            {
                foreach (var (was, now) in done.Moves) GPrefs.Followed(was, now);
                if (move && fromClipboard && !forTest) try { Clipboard.Clear(); } catch (Exception hid) { Log.Hidden(hid); }
                gallery.SetCut(null);
                RefreshGallery();
                if (done.Errors.Count > 0) DarkDialog.Tell(this, move ? "Some couldn't be moved" : "Some couldn't be copied", string.Join("\n", done.Errors.Distinct().Take(5)), s);
                else if (done.Count > 0) Say((move ? "Moved " : "Copied ") + Many(done.Count) + " to " + Path.GetFileName(dir.TrimEnd('\\', '/')) + ". Ctrl+Z undoes it.");
            };
            if (forTest) { done = FileActions.Put(engine, files, dir, move, skip); finish(); return; }
            if (busy) { Say("Still busy with the last one."); return; }
            Work(() => { done = FileActions.Put(engine, files, dir, move, skip); return null; }, e => { if (done != null) finish(); else if (e != null) DarkDialog.Tell(this, "That didn't work", e, s); });
        }

        void UndoFiles()
        {
            if (!FileActions.CanUndo) { Say("There's nothing to undo here. History has the older moves."); return; }
            FileActions.Done done = null;
            Action finish = () =>
            {
                RefreshGallery();
                if (done.Errors.Count > 0) DarkDialog.Tell(this, "Some couldn't go back", string.Join("\n", done.Errors.Distinct().Take(5)), s);
                else Say("Undone");
            };
            if (forTest) { done = FileActions.Undo(engine); finish(); return; }
            if (busy) { Say("Still busy with the last one."); return; }
            Work(() => { done = FileActions.Undo(engine); return null; }, e => { if (done != null) finish(); });
        }

        void RecycleMany(List<string> paths)
        {
            paths = paths.Where(Paths.Exists).ToList();
            if (paths.Count == 0) return;
            foreach (var p in paths) if (!FileActions.CanChange(st, engine.Protected, p, out var why)) { Say(why); return; }
            if (!forTest)
                using (var d = new DarkConfirm(paths.Count == 1 ? "Send it to the Recycle Bin?" : "Send " + paths.Count + " to the Recycle Bin?",
                    string.Join("\n", paths.Take(6).Select(Path.GetFileName)) + (paths.Count > 6 ? "\nand " + (paths.Count - 6) + " more" : "") + "\n\nYou can restore them from there.", "Recycle", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
            FileActions.Done done = null;
            Action finish = () =>
            {
                gallery.ClearPicked();
                RefreshGallery();
                if (done.Errors.Count > 0) DarkDialog.Tell(this, "Couldn't recycle everything", string.Join("\n", done.Errors.Distinct().Take(5)), s);
            };
            if (forTest) { done = FileActions.Recycle(paths); finish(); return; }
            if (busy) { Say("Still busy with the last one."); return; }
            Work(() => { done = FileActions.Recycle(paths); return null; }, e => { if (done != null) finish(); });
        }

        void GalleryRename(string path)
        {
            if (!FileActions.CanChange(st, engine.Protected, path, out var why)) { Say(why); return; }
            RenamePath(path, null, r => { if (r == null) return; FileActions.Moved(r); GPrefs.Followed(r.From, r.To); RefreshGallery(); gallery.Pick(r.To); Say("Renamed. Ctrl+Z undoes it."); });
        }

        void MoveMany(List<string> paths)
        {
            string here = Path.GetDirectoryName(paths[0]);
            string f = FolderPicker.Pick(this, paths.Count == 1 ? "Move " + Path.GetFileName(paths[0]) + " to" : "Move " + paths.Count + " to", here);
            if (f == null) return;
            if (!FileActions.CanAdd(st, engine.Protected, f, out var why)) { DarkDialog.Tell(this, "Can't move it there", why, s); return; }
            Transfer(paths, f, true, false);
        }

        // ------------------------------------------------------------ quick look
        public QuickLookRequest LookForTest;
        void Look(List<GalleryItem> picked)
        {
            if (picked.Count == 1 && picked[0].Folder) { GoFolder(picked[0].Path); return; }
            var files = picked.Where(i => !i.Folder && !i.Gone && File.Exists(i.Path)).ToList();
            if (files.Count == 0) return;
            int index = 0; bool compare = files.Count == 2;
            if (files.Count == 1)
            {
                // one file: the arrows walk through everything on screen
                var one = files[0].Path;
                files = gallery.Shown.Where(i => !i.Folder && !i.Gone && i.Section != "Recent").ToList();
                index = files.FindIndex(i => string.Equals(i.Path, one, StringComparison.OrdinalIgnoreCase));
                if (index < 0) { files = picked.Where(i => !i.Folder).ToList(); index = 0; }
            }
            var req = new QuickLookRequest { Index = index, Compare = compare, Scale = s, Converter = st.Cv.On };
            foreach (var f in files) req.Files.Add((f.Path, FileActions.CanChange(st, engine.Protected, f.Path, out _)));
            if (forTest) { LookForTest = req; return; }
            QuickLook.Open(req, (verb, arg, path) =>
            {
                try { if (!IsDisposed) BeginInvoke((Action)(() => { try { LookDid(verb, arg, path); } catch (Exception ex) { Log.Crash(ex); } })); }
                catch (Exception hid) { Log.Hidden(hid); }
            });
        }

        // what was asked for inside quick look, done here where Undo, History and the converter are
        void LookDid(string verb, string arg, string path)
        {
            if (!File.Exists(path)) { RefreshGallery(); return; }
            Activate();
            if (verb == "rename") GalleryRename(path);
            else if (verb == "move") { if (FileActions.CanChange(st, engine.Protected, path, out var why)) MoveMany(new List<string> { path }); else Say(why); }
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

        void GalleryConvertItems(ToolStripDropDown m, List<string> paths)
        {
            var pictures = paths.Where(p => Formats.FamilyOf(Formats.Ext(p)) == Family.Image && File.Exists(p)).ToList();
            var files = st.Cv.On ? paths.Where(p => File.Exists(p) && Formats.CanConvert(p)).ToList() : new List<string>();
            var targets = files.Count == paths.Count ? CommonTargets(files) : new List<string>();
            if (targets.Count == 0 && pictures.Count < 2) return;
            m.Sep(s);
            if (targets.Count > 0)
            {
                string from = Formats.Ext(files[0]);
                m.Head("Convert to", s);
                foreach (var t in targets.Take(3)) { var target = t; m.Item(Formats.TargetLabel(target, from), () => ConvertHere(files, target), s); }
                if (targets.Count > 3)
                    m.Item("Other formats…", () =>
                    {
                        var at = Cursor.Position;
                        var more = Menus.Make(s);
                        more.Head("Convert to", s);
                        foreach (var t in targets.Skip(3)) { var target = t; more.Item(Formats.TargetLabel(target, from), () => ConvertHere(files, target), s); }
                        more.PopAt(at);
                    }, s);
                if (files.Count == 1 && Presets.Smaller(from) != null) m.Item("Compress…", () => CompressFile(files[0]), s);
            }
            if (pictures.Count >= 2 && pictures.Count == paths.Count) m.Item("One PDF from " + pictures.Count + " photos", () => PhotosToPdf(pictures), s);
        }

        // stays on the Gallery; the queue and its progress are on the Convert page
        void ConvertHere(List<string> files, string target)
        {
            if (!st.Cv.On) return;
            var jobs = new List<ConvertJob>();
            foreach (var f in files.Where(File.Exists))
            {
                var had = cvJobs.FirstOrDefault(j => !j.Done && !j.Running && string.Equals(j.Src, f, StringComparison.OrdinalIgnoreCase));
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
                FileActions.Made(new[] { output });
                RefreshGallery();
                Say("Made " + Path.GetFileName(output));
            };
            if (forTest) { try { task.Wait(); } catch (AggregateException) { } finish(task); }
            else task.ContinueWith(finish, ui);
        }

        // ------------------------------------------------------------ menus
        // several selected, a folder, or empty space. False: one file, which the usual menu handles.
        bool GalleryMenuMore(GalleryItem it)
        {
            var chosen = it == null ? new List<GalleryItem>() : gallery.Picked;
            if (it != null && chosen.Count < 2 && !it.Folder) return false;
            var m = Menus.Make(s);
            var at = Cursor.Position;
            if (it == null)
            {
                m.Item("Paste", () => GalleryAct("paste"), s);
                m.Item("Select all", () => gallery.PickAll(), s);
                if (shownDir != null) { var d = shownDir; m.Item("Open in Explorer", () => OpenPath(d), s); }
                if (FileActions.CanUndo) m.Item("Undo", () => GalleryAct("undo"), s);
                m.Pop();
                return true;
            }
            var paths = chosen.Count >= 2 ? PathsOf(chosen) : new List<string> { it.Path };
            bool can = paths.All(p => FileActions.CanChange(st, engine.Protected, p, out _));
            bool files = chosen.All(x => !x.Folder) && !it.Folder;
            if (paths.Count > 1)
            {
                m.Head(paths.Count + " selected", s);
                if (files) m.Item(paths.Count == 2 ? "Compare side by side" : "Quick look", () => GalleryAct("look"), s, true);
            }
            else
            {
                m.Head(Path.GetFileName(paths[0]), s);
                m.Item("Open", () => GoFolder(paths[0]), s, true);
                m.Item("Open in Explorer", () => OpenPath(paths[0]), s);
            }
            m.Item("Copy", () => GalleryAct("copy"), s);
            if (can) m.Item("Cut", () => GalleryAct("cut"), s);
            if (can && paths.Count == 1) m.Item("Rename…", () => GalleryRename(paths[0]), s);
            m.Item("Tag…", () => TagMenu(paths, at), s);
            if (files) GalleryConvertItems(m, paths);
            if (can)
            {
                m.Sep(s);
                m.Item("Move to another folder…", () => MoveMany(paths), s);
                m.Item("Send to Recycle Bin", () => RecycleMany(paths), s);
            }
            m.Pop();
            return true;
        }

        // the extra rows of one file's menu
        void GalleryFileItems(ToolStripDropDown m, GalleryItem it)
        {
            string path = it.Path;
            bool can = FileActions.CanChange(st, engine.Protected, path, out _);
            var at = Cursor.Position;
            m.Item("Quick look (Space)", () => { gallery.Pick(path); GalleryAct("look"); }, s);
            if (can)
            {
                m.Item("Cut", () => Cut(new List<string> { path }), s);
                m.Item("Rename…", () => GalleryRename(path), s);
                if (it.Linked) m.Item("Send to Recycle Bin", () => RecycleMany(new List<string> { path }), s);
            }
            m.Item("Tag…", () => TagMenu(new List<string> { path }, at), s);
            GalleryConvertItems(m, new List<string> { path });
        }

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
            if (!FileActions.CanAdd(st, engine.Protected, target, out _)) return true;
            effect = FileActions.EffectFor(files, e.AllowedEffect, e.KeyState, target);
            if (effect == DragDropEffects.Move && !files.All(f => FileActions.CanChange(st, engine.Protected, f, out _)))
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

    // "Uni  ›  CSCI 232  ›  Labs" above the folder view: each part is a click back, and a place to drop on
    sealed class GalleryCrumbs : MbControl
    {
        public event Action<string> Go;
        readonly List<(string text, string path, Rectangle at)> parts = new List<(string, string, Rectangle)>();
        readonly Font font;
        string root, label, dir;
        int hover = -1;

        public GalleryCrumbs(float scale) : base(scale) { font = Theme.UiSemi(10f); Visible = false; }

        public void Show(string rootPath, string rootLabel, string at)
        {
            root = rootPath; label = rootLabel; dir = at;
            Visible = root != null;
            Invalidate();
        }

        void Build()
        {
            parts.Clear();
            if (root == null || dir == null) return;
            var all = new List<(string text, string path)>();
            string here = Paths.Full(dir), top = Paths.Full(root);
            while (here != null && !Paths.Same(here, top) && Paths.Under(here, top)) { all.Insert(0, (Path.GetFileName(here), here)); here = Path.GetDirectoryName(here); }
            all.Insert(0, (label, root));
            int Wide(string t) => TextRenderer.MeasureText(t, font, Size.Empty, Ux.L).Width + S(14);
            int sep = S(16), first = 0;
            // too long: the near end matters most
            while (first < all.Count - 1 && all.Skip(first).Sum(a => Wide(a.text) + sep) > Width) first++;
            if (first > 0) all[first] = ("…  " + all[first].text, all[first].path);
            int x = 0;
            foreach (var a in all.Skip(first))
            {
                int w = Math.Min(Wide(a.text), Math.Max(S(20), Width - x));
                parts.Add((a.text, a.path, new Rectangle(x, 0, w, Height)));
                x += w + sep;
            }
        }

        public string At(Point p) { Build(); foreach (var part in parts) if (part.at.Contains(p)) return part.path; return null; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Back(g, this);
            Build();
            for (int i = 0; i < parts.Count; i++)
            {
                var (text, _, at) = parts[i];
                bool last = i == parts.Count - 1;
                Ux.Text(g, text, font, at, i == hover && !last ? Theme.Accent : last ? Theme.Text : Theme.Sub, Ux.C);
                if (!last) Ux.Text(g, "›", font, new Rectangle(at.Right, 0, S(16), Height), Theme.Dim, Ux.C);
            }
        }

        int Hit(Point p) { for (int i = 0; i < parts.Count; i++) if (parts[i].at.Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Cursor = h >= 0 && h < parts.Count - 1 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button != MouseButtons.Left) return; int h = Hit(e.Location); if (h >= 0) Go?.Invoke(parts[h].path); }
        protected override void Dispose(bool disposing) { if (disposing) font.Dispose(); base.Dispose(disposing); }
    }
}
