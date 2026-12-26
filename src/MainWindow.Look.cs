using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Quick look from every list, "Edit" for pictures, and the S and E keys. The Gallery's own way in is in MainWindow.Gallery.cs.
    partial class MainWindow
    {
        // a list whose rows stand for files. It is asked for when needed: a new size or theme builds the lists again
        void LooksAt(Func<RowList> list, Func<RowItem, string> path)
        {
            var l = list();
            l.LookPath = path;
            l.LookKey += row => LookRow(list, l.PathOf(row), false);
        }

        void LookRow(Func<RowList> list, string path, bool edit)
        {
            if (string.IsNullOrEmpty(path)) { Say("That file isn't there any more."); return; }
            if (Directory.Exists(path)) { Say("That's a folder. Enter opens it."); return; }
            var req = NewLook();
            // the order on screen, each file once; one that went away meanwhile says so when its turn comes
            req.Files.AddRange(list().Rows.Where(r => !r.Header).Select(list().PathOf).Where(p => !string.IsNullOrEmpty(p) && (Path.GetExtension(p).Length > 0 || !Directory.Exists(p))).Distinct(StringComparer.OrdinalIgnoreCase));
            req.Index = req.Files.FindIndex(f => Paths.Same(f, path));
            if (req.Index < 0) { req.Files.Insert(0, path); req.Index = 0; }
            req.Back = at => { var l = list(); if (l != null && !l.IsDisposed) { l.LookedAt(at); l.Focus(); } };
            StartLook(req, edit);
        }

        QuickLookRequest NewLook()
        {
            var opened = DateTime.UtcNow.AddMinutes(-1);
            return new QuickLookRequest { Converter = st.Cv.On, MayChange = p => Ops.MayChange(p, out _), Follow = p => WhereNow(p, opened) };
        }

        void StartLook(QuickLookRequest req, bool edit)
        {
            req.Straight = edit;
            LookForTest = req;
            if (!forTest || LookOpensForTest) OpenLook(req);
        }

        // straight into the editor, from the page he is on; leaving it comes back to that page
        void EditPicture(string path)
        {
            if (!QuickLookView.MayEdit(path)) return;
            if (!File.Exists(path)) { Say("That file isn't there any more."); return; }
            var from = ListHere();
            if (from != null) { LookRow(ListHere, path, true); return; }
            var req = NewLook(); req.Files.Add(path);
            StartLook(req, true);
        }

        void EditPlaying(string path) { ClosePlayer(); EditPicture(path); }

        // "Quick look" and "Edit" for one file, the same rows in every menu
        void LookItems(ToolStripDropDown m, string path, Action look)
        {
            if (!File.Exists(path)) return;
            m.Item("Quick look  (Space)", look, s);
            if (QuickLookView.MayEdit(path)) m.Item("Edit  (E)", () => EditPicture(path), s);
        }

        // the list on the page he is on (null: the Gallery, or a page without one)
        RowList ListHere()
        {
            var l = page == 0 ? recent : page == PDownloads ? dlList : page == PHistory ? list : page == PLeft ? leftList : page == PCleanup ? cleanList : page == ConvertPage ? cvList : page == PFolders ? driveList : null;
            return l != null && !l.IsDisposed && l.Visible ? l : null;
        }

        List<string> ChosenHere()
        {
            if (page == PGallery) return gallery == null ? new List<string>() : PathsOf(gallery.Picked).Where(Paths.Exists).ToList();
            var l = ListHere();
            if (l == null) return new List<string>();
            return (l.Rows.Any(r => r.Checkable) ? l.Rows.Where(r => !r.Header && r.Checkable && r.Check) : l.Selected).Select(l.PathOf).Where(p => !string.IsNullOrEmpty(p) && Paths.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // S: what is chosen goes on the Shelf; with nothing chosen the Shelf opens. E: the one chosen picture opens in the editor.
        // Only plain keys, and never while he types or a menu, a player or the editor has them.
        bool PageKey(Keys k)
        {
            // E on the video that is playing
            if (k == Keys.E && SetUp && !Typing && look == null && player != null && QuickLookView.MayEdit(player.Path)) { EditPlaying(player.Path); return true; }
            if (k != Keys.S && k != Keys.E || !SetUp || Typing || player != null || look != null && (look.Editing || k == Keys.E)) return false;
            if (k == Keys.S)
            {
                var files = look != null ? new List<string> { look.Current } : ChosenHere();
                if (files.Count == 0) { ShowShelf(); return true; }
                PutOnShelf(files);
                return true;
            }
            var one = ChosenHere();
            if (one.Count != 1 || !QuickLookView.MayEdit(one[0])) return false;
            EditPicture(one[0]);
            return true;
        }
        public RowList HomeListForTest => recent;
        public DarkBox HistoryBoxForTest => search;
        public bool PageKeyForTest(Keys k) => PageKey(k);
        public bool ShelfShownForTest;
        void ShowShelf() { ShelfShownForTest = true; if (!forTest) ShelfStore.Show(); }

        // it stays in the background, so more can be picked; an open Shelf shows them at once
        void PutOnShelf(List<string> files)
        {
            int added = ShelfStore.Add(files);
            if (!forTest) FindMessages.Post(FindMessages.ShelfNew);
            string what = files.Count == 1 ? Path.GetFileName(files[0]) : files.Count + " files";
            string say = added > 0 ? "Put " + what + " on the Shelf" : files.Count == 1 ? what + " is already on the Shelf" : "They're already on the Shelf";
            if (look != null) look.Say(say); else Say(say);
        }
    }
}
