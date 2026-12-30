using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // What every list page shares: the View button, right-click menus that act on everything selected, and copying files.
    partial class MainWindow
    {
        readonly Dictionary<string, FlatBtn> viewBtns = new Dictionary<string, FlatBtn>();
        public FlatBtn ViewBtnForTest(string page) => viewBtns.TryGetValue(page, out var b) ? b : null;

        // the View button (Details, List, Tiles, Large icons); each page keeps its own choice in settings.ini
        FlatBtn ViewBtn(Control p, RowList list, string page, int x, int y, bool right = true)
        {
            list.View = ListViews.Get(st, page);
            FlatBtn b = null;
            b = Btn(p, "", x, y, S(38), () => ListViews.Pick(list, s, v => SetView(page, list, v)), false, right);
            b.Height = S(36);
            viewBtns[page] = b; ShowView(page, list);
            b.Width = b.GlyphWidth; b.Left = x + S(166) - b.Width;   // x: where a button of 166 would start
            return b;
        }
        static string Clip(string name) => name == null ? "" : name.Length > 48 ? name.Substring(0, 45) + "…" : name;
        static string ViewText(RowView v) => "View: " + RowList.ViewName(v);

        public void SetView(string page, RowList list, RowView v)
        {
            list.View = v;
            st.Views = ListViews.Set(st.Views, page, v);
            Save();
            ShowView(page, list);
        }
        // the button wears the view it is on; its hint says it in words
        void ShowView(string page, RowList list)
        {
            if (!viewBtns.TryGetValue(page, out var b)) return;
            b.Glyph = RowList.ViewGlyph(list.View); b.AccessibleName = ViewText(list.View);
            Hints.Set(navTip, b, b.AccessibleName);
            b.Invalidate();
        }

        // copies files the way Explorer's Copy does, ready to paste into a folder or a chat
        void CopyFiles(IEnumerable<string> paths)
        {
            var list = paths.Where(p => !string.IsNullOrEmpty(p) && Paths.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count == 0) return;
            if (list.Count == 1) { CopyFile(list[0]); return; }
            try
            {
                var data = new DataObject();
                var sc = new System.Collections.Specialized.StringCollection();
                sc.AddRange(list.ToArray());
                data.SetFileDropList(sc);
                Clipboard.SetDataObject(data, true);
            }
            catch (Exception ex) { Log.Crash(ex); DarkDialog.Tell(this, "Couldn't copy them", ex.Message, s); }
        }

        static void CopyText(string text) { try { if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text); } catch (Exception ex) { Log.Crash(ex); } }


        // ------------------------------------------------------------ History and Home's recent moves
        static string Here(MoveRecord m) => m.State == MoveState.Undone ? m.RestoredTo : m.State == MoveState.Done ? m.To : null;

        void MovesMenu(MoveList list, MoveRecord clicked)
        {
            var picked = list.SelectedMoves;
            if (picked.Count == 0) picked = new List<MoveRecord> { clicked };
            var m = Menus.Make(s);
            if (picked.Count == 1)
            {
                var one = picked[0];
                string where = Here(one);
                bool there = Paths.Exists(where ?? "");
                m.Head(Clip(one.Name), s);
                if (there)
                {
                    var paths = new List<string> { where };
                    IconsFor(m, paths, open: () => OnMoveAct(one, "open"), rename: () => { if (one.State == MoveState.Done && File.Exists(one.To)) RenameMove(one); else RenamePath(where); });
                    m.Item("Show in folder", () => OnMoveAct(one, "show"), s);
                    LookItems(m, where, () => LookRow(() => list == this.list ? this.list : recent, where, false));
                    ConvertToSub(m, paths);
                    if (one.State == MoveState.Done && File.Exists(one.To)) MoveSub(m, paths, TypeMoves(one));
                    else MoveSub(m, paths);
                    m.StarItem(paths, s);
                    m.SendToPhone(paths, s);
                    if (one.State == MoveState.Done) m.Item("Undo this move", () => OnMoveAct(one, "undo"), s);
                    WrongPlaceItems(m, one);
                    var more = m.Sub("More", s).DropDown;
                    more.Item("Copy path", () => CopyText(where), s);
                    more.Item("Put on the Shelf", () => ShelveFiles(paths), s);
                }
                else if (MoveList.IsGone(one))
                {
                    m.Head("Deleted, was in " + Path.GetFileName(Path.GetDirectoryName(where)), s);
                    m.Item("Remove from this list", () => TakeOff(list, picked), s);
                    m.Item("Remove all deleted", RemoveAllGone, s);
                }
                else if (one.State != MoveState.Failed) m.Head("The file isn't there right now", s);
                if (!MoveList.IsGone(one)) m.Item("Remove from this list", () => TakeOff(list, picked), s);
            }
            else
            {
                var here = picked.Select(Here).Where(p => p != null && Paths.Exists(p)).ToList();
                var undoable = picked.Where(x => x.State == MoveState.Done && Paths.Exists(x.To)).ToList();
                m.Head(picked.Count + " selected", s);
                if (here.Count > 0)
                {
                    IconsFor(m, here, open: () => { foreach (var p in here.Take(8)) if (File.Exists(p) && !GalleryItem.IsProgram(p)) OpenPath(p); });
                    m.Item("Show in folder", () => ShowInFolder(here[0]), s);
                    ConvertToSub(m, here);
                    MoveSub(m, here);
                    m.StarItem(here, s);
                    m.SendToPhone(here, s);
                }
                if (undoable.Count > 0) m.Item("Undo " + undoable.Count + (undoable.Count == 1 ? " move" : " moves"), () => UndoMany(undoable), s);
                m.Item("Remove from this list", () => TakeOff(list, picked), s);
                var more = m.Sub("More", s).DropDown;
                if (here.Count > 0)
                {
                    more.Item("Copy paths", () => CopyText(string.Join(Environment.NewLine, here)), s);
                    more.Item("Put on the Shelf", () => ShelveFiles(here), s);
                }
                more.Item("Select all  (Ctrl+A)", list.SelectAll, s);
            }
            m.Pop();
        }

        // the type folders for a sorted file: moving it there is also how a wrong guess is corrected
        List<(string, Action)> TypeMoves(MoveRecord m)
        {
            var list = new List<(string, Action)>();
            foreach (var k in Kinds.All)
            {
                if (k == m.Kind || k == Kind.Folders || k == Kind.Custom || !st.Types[k].On || Paths.Same(st.TargetDir(k), Path.GetDirectoryName(m.To))) continue;
                var kind = k;
                list.Add((st.Name(k), () => MoveTo(m, kind)));
            }
            foreach (var c in MyTypes.Where(c => c.On && !Paths.Same(st.CustomDir(c), Path.GetDirectoryName(m.To))))
            {
                var name = c.Name;
                list.Add((c.Name, () => MoveTo(m, Kind.Custom, name)));
            }
            return list;
        }

        void UndoMany(List<MoveRecord> moves)
        {
            Work(() =>
            {
                int ok = 0; string err = null;
                foreach (var x in moves) { string e = engine.Undo(x.Id); if (e == null) ok++; else err = e; }
                return ok == moves.Count ? null : "Put " + ok + " of " + moves.Count + " back. " + err;
            }, err => { if (err != null) DarkDialog.Tell(this, "Couldn't undo them all", err, s); });
        }

        // ------------------------------------------------------------ Rename (History, Home and Downloads rows)
        public Func<string, string> RenameAnswerForTest;   // tests type the name here instead of the dialog
        public string RenamedForTest;

        public void RenameForTest(string path) => RenamePath(path);
        public MoveList HistoryListForTest => list;
        void RenameMove(MoveRecord m) { if (m != null && m.State == MoveState.Done) RenamePath(m.To, m.Site); }

        // renames the real file; the history records it, so Undo, Downloads and History all follow the new name
        void RenamePath(string path, string site = null, Action<MoveRecord> after = null)
        {
            if (string.IsNullOrEmpty(path) || !Paths.Exists(path)) { DlFlash("Couldn't find " + Path.GetFileName(path ?? "") + ". It was moved or deleted."); return; }
            string name = Path.GetFileName(path);
            string suggest = null;
            if (!Directory.Exists(path) && Path.GetExtension(name).Length == 0)
            {
                try { string g = Sniff.NameWithEnding(path); if (g != null) suggest = Path.GetFileName(g); } catch (Exception hid) { Log.Hidden(hid); }
            }
            string typed;
            Func<string, string> rule = t =>
            {
                string n = Engine.TidyName(path, t);
                string bad = Engine.BadName(n);
                if (bad != null) return bad;
                if (n == name) return "";
                string to = Path.Combine(Path.GetDirectoryName(path), n);
                if (!string.Equals(to, path, StringComparison.OrdinalIgnoreCase) && Paths.Exists(to)) return "There's already something called " + n + " there.";
                return null;
            };
            // anything unexpected in the check shows as a message in the box, never a crash dialog
            Func<string, string> check = t => { try { return rule(t); } catch (Exception ex) { Log.Crash(ex); return "Refill can't use that name."; } };
            if (RenameAnswerForTest != null) typed = RenameAnswerForTest(name);
            else
                using (var d = new RenameBox(name, suggest, t => { var e = check(t); return e == "" ? "That's already its name." : e; }, s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    typed = d.Value;
                }
            if (typed == null) return;
            MoveRecord r = null; string err = null;
            Work(() => { r = engine.Rename(path, typed, out err, site, after == null ? null : FileOps.NewBatch()); return err; }, e =>
            {
                if (e != null) { DarkDialog.Tell(this, "Couldn't rename it", e, s); return; }
                RenamedForTest = r?.To;
                DlFlash("Renamed to " + Path.GetFileName(r.To) + ". Undo is in History.");
                ShowDownloads();
                after?.Invoke(r);
            });
        }

        // ------------------------------------------------------------ Downloads: several at once
        bool DownloadsMenuMany()
        {
            var picked = dlList.Selected.Select(r => r.Tag).OfType<DlItem>().ToList();
            if (picked.Count < 2) return false;
            var m = Menus.Make(s);
            m.Head(picked.Count + " selected", s);
            var done = picked.Where(x => x.State == "done" && Paths.Exists(DlNow(x))).ToList();
            var files = done.Select(x => DlNow(x)).ToList();
            if (files.Count > 0)
            {
                IconsFor(m, files, open: () => { foreach (var p in files.Take(8)) if (File.Exists(p) && !GalleryItem.IsProgram(p)) OpenPath(p); },
                    copy: () => { CopyFiles(files); DlFlash("Copied " + files.Count + " files. Paste them into a folder or a chat."); ShowDownloads(); },
                    delete: () => DeleteFilesAsk(files, r => ForgetDownloads(done.Where((x, i) => r.Paths.Contains(files[i], StringComparer.OrdinalIgnoreCase)).ToList())));
                m.Item("Show in folder", () => ShowInFolder(files[0]), s);
                ConvertToSub(m, files);
                MoveSub(m, files);
                m.StarItem(files, s);
                m.SendToPhone(files, s);
            }
            var going = picked.Where(x => x.State == "active" || x.State == "waiting").ToList();
            var paused = picked.Where(x => x.State == "paused").ToList();
            var failed = picked.Where(x => x.State == "error").ToList();
            if (going.Count > 0) m.Item("Pause " + going.Count, () => DlDo(() => { string e = null; foreach (var x in going) e = Downloads.Pause(x.Id) ?? e; return e; }), s);
            if (paused.Count > 0) m.Item("Resume " + paused.Count, () => DlDo(() => { string e = null; foreach (var x in paused) e = Downloads.Resume(st, x.Id) ?? e; return e; }), s);
            if (failed.Count > 0) m.Item("Try " + failed.Count + " again", () => DlDo(() => { string e = null; foreach (var x in failed) e = Downloads.Retry(st, x.Id) ?? e; return e; }), s);
            var ranked = picked.Where(Downloads.CanPrioritise).ToList();
            if (ranked.Count > 0) PriorityMenu(m, ranked);
            var finished = picked.Where(x => !x.Unfinished).ToList();
            var more = m.Sub("More", s).DropDown;
            if (files.Count > 0)
            {
                more.Item("Copy paths", () => CopyText(string.Join(Environment.NewLine, files)), s);
                more.Item("Put on the Shelf", () => ShelveFiles(files), s);
            }
            more.Item("Select all  (Ctrl+A)", dlList.SelectAll, s);
            if (finished.Count > 0) { m.Sep(s); m.Item("Remove " + finished.Count + " from the list", () => ForgetDownloads(finished), s); }
            m.Pop();
            return true;
        }

        void ForgetDownloads(List<DlItem> items) => DlDo(() => { string e = null; foreach (var x in items) e = Downloads.Forget(x.Id) ?? e; return e; });

        // the Delete key on Downloads takes finished rows off the list (the files stay; Delete the file is in the menu)
        void DownloadsDeleteKey()
        {
            var finished = dlList.Selected.Select(r => r.Tag).OfType<DlItem>().Where(x => !x.Unfinished).ToList();
            if (finished.Count == 0) return;
            ForgetDownloads(finished);
            DlFlash(finished.Count == 1 ? "Removed " + finished[0].Name + " from the list. The file is still there." : "Removed " + finished.Count + " from the list. The files are still there.");
        }

        // ------------------------------------------------------------ Clean up and Left alone
        void CleanMenu(RowItem row)
        {
            if (!(row.Tag is Suggestion sg)) return;
            var picked = cleanList.Selected.Count > 1 && cleanList.Selected.Contains(row) ? cleanList.Selected.Where(r => r.Tag is Suggestion).ToList() : new List<RowItem> { row };
            var paths = picked.Select(r => ((Suggestion)r.Tag).Path).Where(p => Paths.Exists(p)).ToList();
            var m = Menus.Make(s);
            m.Head(picked.Count > 1 ? picked.Count + " selected" : Clip(Path.GetFileName(sg.Path)), s);
            if (paths.Count > 0)
            {
                IconsFor(m, paths, open: picked.Count == 1 ? () => OpenPath(paths[0]) : (Action)null);
                m.Item("Show in folder", () => ShowInFolder(paths[0]), s);
                if (paths.Count == 1) LookItems(m, paths[0], () => LookRow(() => cleanList, paths[0], false));
                m.StarItem(paths, s);
                m.SendToPhone(paths, s);
            }
            var listed = picked.Select(r => (Suggestion)r.Tag).Where(x => x.Category == Cleanup.Added).ToList();
            if (listed.Count > 0) m.Item("Take off the list", () => TakeOffCleanup(listed), s);
            bool all = picked.All(r => r.Check);
            m.Item(all ? "Don't recycle " + (picked.Count > 1 ? "these" : "this one") : "Tick to recycle", () => { foreach (var r in picked.Where(r => r.Checkable)) r.Check = !all; cleanList.Invalidate(); UpdateRecycleBtn(); }, s);
            var more = m.Sub("More", s).DropDown;
            if (paths.Count > 0)
            {
                more.Item("Copy path", () => CopyText(string.Join(Environment.NewLine, paths)), s);
                more.Item("Put on the Shelf", () => ShelveFiles(paths), s);
            }
            more.Item("Tick all  (Ctrl+A)", () => { cleanList.SelectAll(); UpdateRecycleBtn(); }, s);
            more.Item("Untick all", () => { foreach (var r in cleanList.Rows.Where(r => !r.Header && r.Checkable)) r.Check = false; cleanList.Invalidate(); UpdateRecycleBtn(); }, s);
            m.Pop();
        }

        void LeftMenu(RowItem row)
        {
            var picked = leftList.Selected.Count > 1 ? leftList.Selected.ToList() : new List<RowItem> { row };
            var paths = picked.Select(r => r.Tag).OfType<LeftEntry>().Select(x => x.Path).Where(p => Paths.Exists(p)).ToList();
            bool one = picked.Count == 1 && row.Tag is LeftEntry;
            var m = Menus.Make(s);
            m.Head(one ? Clip(Path.GetFileName(((LeftEntry)row.Tag).Path)) : picked.Count + " selected", s);
            if (paths.Count > 0)
            {
                IconsFor(m, paths, open: one ? () => OnLeftAct(row, "open") : (Action)null);
                if (one) m.Item("Sort it now", () => OnLeftAct(row, "sort"), s, true);
                m.Item("Show in folder", () => ShowInFolder(paths[0]), s);
                if (paths.Count == 1) LookItems(m, paths[0], () => LookRow(() => leftList, paths[0], false));
                ConvertToSub(m, paths);
                MoveSub(m, paths);
                m.StarItem(paths, s);
                m.SendToPhone(paths, s);
            }
            if (one) m.Item("Never touch it", () => OnLeftAct(row, "never"), s);
            var more = m.Sub("More", s).DropDown;
            if (paths.Count > 0)
            {
                more.Item(paths.Count == 1 ? "Copy path" : "Copy paths", () => CopyText(string.Join(Environment.NewLine, paths)), s);
                more.Item("Put on the Shelf", () => ShelveFiles(paths), s);
            }
            more.Item("Select all  (Ctrl+A)", leftList.SelectAll, s);
            m.Pop();
        }
    }
}
