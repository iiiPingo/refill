using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // a list that can say where it stands and go back there: how far down it is, and what is picked
    interface IKeepsPlace
    {
        int Down { get; set; }
        List<string> PickedKeys { get; set; }
    }

    // Back and Forward, like a browser: the mouse's side buttons, a keyboard's back and forward keys, and Alt with an arrow.
    // One trail for the whole window: a page, a pill or folder in the Gallery, a drive and its map, a Settings section.
    // And Ctrl+Z / Ctrl+Y for the file jobs he did himself.
    partial class MainWindow
    {
        sealed class Place
        {
            public int Page;
            public string Filter, Dir, Drive, Section;
            public int Tab;
            public List<string> Map;
            public int Scroll;
            public List<(string kind, int down, List<string> picked)> Lists = new List<(string, int, List<string>)>();
            public string Key => string.Join("|", Page, Filter, Dir, Drive, Tab, Map == null ? "" : string.Join("/", Map), Section);
        }
        readonly List<Place> trail = new List<Place>();
        int trailAt, tripDepth;
        bool going;
        public string WhereForTest => Here().Key;

        Panel PageNow => page >= 0 && page < pagePanels.Count ? pagePanels[page] : null;

        static IEnumerable<IKeepsPlace> ListsIn(Control c)
        {
            foreach (Control x in c.Controls)
            {
                if (x is IKeepsPlace k) yield return k;
                else foreach (var y in ListsIn(x)) yield return y;
            }
        }

        Place Here()
        {
            var p = new Place { Page = page };
            if (page == PGallery) { p.Filter = galleryFilter; p.Dir = FolderModeOf() != null ? shownDir : null; }
            if (page == PStats && driveOpen) { p.Drive = driveRoot; p.Tab = driveTabs.Index; p.Map = p.Tab == DMap ? driveMap.Path : null; }
            if (page == SettingsPage) p.Section = secKey;
            var on = PageNow;
            if (on == null) return p;
            var scrolls = page == SettingsPage && secKey != null && secPanels.TryGetValue(secKey, out var sec) ? sec : on;
            p.Scroll = -scrolls.AutoScrollPosition.Y;
            foreach (var l in ListsIn(on)) p.Lists.Add((l.GetType().Name, l.Down, l.PickedKeys));
            return p;
        }

        // every step to another place goes through here, so the trail knows where he was and how it looked
        void Trip(Action step)
        {
            if (going || tripDepth > 0 || !SetUp || pagePanels.Count == 0) { tripDepth++; try { step(); } finally { tripDepth--; } return; }
            if (trail.Count == 0) { trail.Add(Here()); trailAt = 0; }
            else trail[trailAt] = Here();
            string was = trail[trailAt].Key;
            gallery?.Settle(0, null);
            tripDepth++;
            try { step(); }
            finally { tripDepth--; }
            var now = Here();
            if (now.Key == was) return;
            trail.RemoveRange(trailAt + 1, trail.Count - trailAt - 1);
            trail.Add(now);
            if (trail.Count > 100) trail.RemoveAt(0);
            trailAt = trail.Count - 1;
            CapDirty();
        }

        // a place that has gone since (a folder deleted, a drive pulled out, a page switched off) is stepped over
        bool StillThere(Place p)
        {
            try
            {
                if (p.Page == PGallery)
                    return (!p.Filter.StartsWith("link:") || st.Linked.Any(x => x.ChipKey == p.Filter && x.Gallery)) && (p.Filter != "pour" || PourDir() != null) && (p.Dir == null || Directory.Exists(p.Dir));
                if (p.Drive != null) return forTest || Directory.Exists(p.Drive);
                return NavShown(p.Page);
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        // -1 back, +1 forward; false when there is no such step
        public bool Browse(int dir)
        {
            if (!SetUp || busyElsewhere) return false;
            if (KitMenu.Current != null) { KitMenu.Current.Close(); if (dir < 0) return true; }
            if (look != null) { if (dir < 0) { if (look.Editing) look.EditBack(); else CloseLook(true); } return true; }
            if (player != null) { if (dir < 0) ClosePlayer(); return true; }
            if (trail.Count == 0) return false;
            string here = Here().Key;
            trail[trailAt] = Here();
            int to = trailAt + dir;
            while (to >= 0 && to < trail.Count && (!StillThere(trail[to]) || trail[to].Key == here)) { trail.RemoveAt(to); if (dir < 0) { trailAt--; to--; } }
            if (to < 0 || to >= trail.Count) return false;
            trailAt = to;
            going = true;
            try { GoTo(trail[to]); }
            finally { going = false; }
            CapDirty();
            return true;
        }
        bool busyElsewhere => IsHandleCreated && !forTest && !Native.IsWindowEnabled(Handle);   // a dialog is up

        void GoTo(Place p)
        {
            if (p.Page == PGallery)
            {
                galleryFilter = p.Filter;
                var lf = st.Linked.FirstOrDefault(x => x.ChipKey == p.Filter);
                if (lf != null && p.Dir != null) folderAt[lf.Id] = p.Dir;
                gallery.Settle(p.Lists.Count > 0 ? p.Lists[0].down : 0, p.Lists.Count > 0 ? p.Lists[0].picked : null);
            }
            if (page != p.Page) ShowPage(p.Page);
            else if (p.Page == PGallery) RefreshGallery();
            if (p.Page == PStats)
            {
                if (p.Drive == null) { if (driveOpen) CloseDrive(); }
                else
                {
                    if (!driveOpen || driveRoot != p.Drive) OpenDrive(p.Drive);
                    if (driveTabs.Index != p.Tab) { driveTabs.Index = p.Tab; drivePreview = null; ShowDrive(); }
                    if (p.Map != null) driveMap.Path = p.Map;
                }
            }
            if (p.Page == SettingsPage && p.Section != null && p.Section != secKey) SelectSection(p.Section, true, true);
            PutBack(p);
            // what a page fills in just after it opens would move it again
            if (IsHandleCreated && !forTest) BeginInvoke((Action)(() => { if (!IsDisposed && page == p.Page && Here().Key == p.Key) PutBack(p); }));
            if (p.Page == PGallery && !forTest) gallery.Focus();
        }

        void PutBack(Place p)
        {
            var on = PageNow;
            if (on == null) return;
            var scrolls = page == SettingsPage && secKey != null && secPanels.TryGetValue(secKey, out var sec) ? sec : on;
            if (scrolls.AutoScroll) try { scrolls.AutoScrollPosition = new Point(0, p.Scroll); } catch (Exception hid) { Log.Hidden(hid); }
            var lists = ListsIn(on).ToList();
            for (int i = 0; i < lists.Count && i < p.Lists.Count; i++)
                if (lists[i].GetType().Name == p.Lists[i].kind && !(lists[i] is GalleryView)) { lists[i].PickedKeys = p.Lists[i].picked; lists[i].Down = p.Lists[i].down; }
        }

        // the side buttons, wherever in the window the mouse is
        sealed class SideButtons : IMessageFilter
        {
            readonly MainWindow w;
            public SideButtons(MainWindow window) { w = window; }
            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != 0x020B && m.Msg != 0x020C && m.Msg != 0x020D) return false;   // WM_XBUTTONDOWN, UP, DBLCLK
                if (w.IsDisposed || !w.IsHandleCreated || !w.Owns(m.HWnd)) return false;
                int which = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                // on the press, as browsers on Windows do; a fast second press comes as a double click
                if (m.Msg != 0x020C) try { w.Browse(which == 1 ? -1 : 1); } catch (Exception ex) { Log.Crash(ex); }
                return true;   // or Windows turns the release into a second "back" (WM_APPCOMMAND)
            }
        }
        SideButtons sides;
        public bool SideButtonForTest(IntPtr window, int which, int msg = 0x020B)
        {
            var m = Message.Create(window, msg, (IntPtr)(which << 16), IntPtr.Zero);
            return new SideButtons(this).PreFilterMessage(ref m);
        }

        // true = the key was one of these
        bool TrailKey(Keys k)
        {
            if (k == Keys.BrowserBack || k == (Keys.Alt | Keys.Left)) { Browse(-1); return true; }
            if (k == Keys.BrowserForward || k == (Keys.Alt | Keys.Right)) { Browse(1); return true; }
            bool undo = k == (Keys.Control | Keys.Z), redo = k == (Keys.Control | Keys.Y) || k == (Keys.Control | Keys.Shift | Keys.Z);
            if (!undo && !redo || look != null || player != null || !SetUp) return false;
            if (Typing) return false;   // a text box has an undo of its own
            if (undo) UndoJob(); else RedoJob();
            return true;
        }
        bool Typing { get { Control c = this; while (c is ContainerControl b && b.ActiveControl != null) c = b.ActiveControl; return c is TextBoxBase; } }
        public bool TrailKeyForTest(Keys k) => TrailKey(k);

        // ------------------------------------------------------------ undo and redo, one job at a press
        void UndoJob()
        {
            string batch = Ops.LastBatch();
            if (batch == null) { Flash("Nothing to undo"); return; }
            string what = Ops.Describe(batch);
            Run("Undo", c => Ops.Undo(batch), r => Told(r, "Undid: " + what, "Couldn't undo it", "Redo", RedoJob));
        }

        void RedoJob()
        {
            string what = Ops.LastUndone;
            if (what == null) { Flash("Nothing to redo"); return; }
            Run("Redo", c => Ops.Redo(c), r => Told(r, "Did again: " + what, "Couldn't do it again", "Undo", UndoJob));
        }

        void Run(string title, Func<OpControl, OpResult> job, Action<OpResult> then)
        {
            if (forTest) then(job(null)); else if (!busy) FileJob(title, job, then);
        }

        void Told(OpResult r, string said, string failed, string word, Action other)
        {
            RefreshGallery(); BigChanged();
            if (SetUp) { RefreshMoves(true); RefreshLeft(true); RefreshDownloads(true); }
            if (r.Paths.Count == 0 && r.Errors.Count > 0) { if (forTest) FlashedForTest = r.Errors[0]; else DarkDialog.Tell(this, failed, Lines(r.Errors), s); return; }
            if (undoBar == null) { undoBar = new UndoBar(s); Controls.Add(undoBar); }
            undoBar.Offer(r.Errors.Count == 0 ? said : said + ", but not all of it: " + r.Errors[0], other, word);
        }
    }
}
