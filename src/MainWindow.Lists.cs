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
            b = Btn(p, ViewText(list.View), x, y, S(166), () => ListViews.Pick(list, s, v => SetView(page, list, v)), false, right);
            viewBtns[page] = b;
            return b;
        }
        static string Clip(string name) => name == null ? "" : name.Length > 48 ? name.Substring(0, 45) + "…" : name;
        static string ViewText(RowView v) => "View: " + RowList.ViewName(v);

        public void SetView(string page, RowList list, RowView v)
        {
            list.View = v;
            st.Views = ListViews.Set(st.Views, page, v);
            Save();
            if (viewBtns.TryGetValue(page, out var b)) { b.Text = ViewText(v); b.Invalidate(); }
            if (page == "downloads") LayoutDlBar();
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
                    m.Item("Open", () => OnMoveAct(one, "open"), s, true);
                    m.Item("Show in folder", () => OnMoveAct(one, "show"), s);
                    m.Item("Copy", () => CopyFiles(new[] { where }), s);
                    m.Item("Copy path", () => CopyText(where), s);
                }
                if (one.State == MoveState.Done && File.Exists(one.To))
                {
                    m.Item("Move to another folder…", () => MoveMenu(one), s);
                    m.Item("Rename…", () => RenameMove(one), s);
                    ConvertItems(m, where);
                }
                if (one.State == MoveState.Done && there) { m.Sep(s); m.Item("Undo", () => OnMoveAct(one, "undo"), s); }
                if (!there && one.State != MoveState.Failed) m.Head("The file isn't there anymore", s);
            }
            else
            {
                var here = picked.Select(Here).Where(p => p != null && Paths.Exists(p)).ToList();
                var undoable = picked.Where(x => x.State == MoveState.Done && Paths.Exists(x.To)).ToList();
                m.Head(picked.Count + " selected", s);
                if (here.Count > 0)
                {
                    m.Item("Copy " + here.Count + (here.Count == 1 ? " file" : " files"), () => CopyFiles(here), s, true);
                    m.Item("Copy paths", () => CopyText(string.Join(Environment.NewLine, here)), s);
                    m.Item("Show in folder", () => ShowInFolder(here[0]), s);
                }
                if (undoable.Count > 0)
                {
                    m.Sep(s);
                    m.Item("Undo " + undoable.Count + (undoable.Count == 1 ? " move" : " moves"), () => UndoMany(undoable), s);
                }
                m.Sep(s);
                m.Item("Select all  (Ctrl+A)", list.SelectAll, s);
            }
            m.Pop();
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
            var files = picked.Where(x => x.State == "done").Select(x => DlNow(x)).Where(p => Paths.Exists(p)).ToList();
            if (files.Count > 0)
            {
                m.Item("Copy " + files.Count + (files.Count == 1 ? " file" : " files"), () => { CopyFiles(files); DlFlash("Copied " + files.Count + " files. Paste them into a folder or a chat."); ShowDownloads(); }, s, true);
                m.Item("Copy paths", () => CopyText(string.Join(Environment.NewLine, files)), s);
                m.Item("Show in folder", () => ShowInFolder(files[0]), s);
            }
            var going = picked.Where(x => x.State == "active" || x.State == "waiting").ToList();
            var paused = picked.Where(x => x.State == "paused").ToList();
            var failed = picked.Where(x => x.State == "error").ToList();
            if (going.Count > 0) m.Item("Pause " + going.Count, () => DlDo(() => { string e = null; foreach (var x in going) e = Downloads.Pause(x.Id) ?? e; return e; }), s);
            if (paused.Count > 0) m.Item("Resume " + paused.Count, () => DlDo(() => { string e = null; foreach (var x in paused) e = Downloads.Resume(st, x.Id) ?? e; return e; }), s);
            if (failed.Count > 0) m.Item("Try " + failed.Count + " again", () => DlDo(() => { string e = null; foreach (var x in failed) e = Downloads.Retry(st, x.Id) ?? e; return e; }), s);
            var finished = picked.Where(x => !x.Unfinished).ToList();
            m.Sep(s);
            if (finished.Count > 0) m.Item("Remove " + finished.Count + " from the list", () => ForgetDownloads(finished), s);
            var deletable = picked.Where(x => x.State == "done" && File.Exists(DlNow(x))).ToList();
            if (deletable.Count > 0)
                m.Item("Delete " + deletable.Count + (deletable.Count == 1 ? " file" : " files"), () =>
                {
                    using (var d = new DarkConfirm("Delete " + deletable.Count + " files?", "They go to the Recycle Bin, so you can get them back from there.", "Delete", s))
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                    int bad = 0, big = 0;
                    var gone = new List<DlItem>();
                    foreach (var x in deletable) { if (Native.Recycle(DlNow(x))) gone.Add(x); else { bad++; if (Native.LastRecycleWhy != null) big++; } }
                    if (gone.Count > 0) ForgetDownloads(gone);
                    if (bad > 0) DarkDialog.Tell(this, "Couldn't delete " + bad + (bad == 1 ? " file" : " files"),
                        big == bad ? (bad == 1 ? "It's" : "They're") + " too big for the Recycle Bin, so Windows would delete " + (bad == 1 ? "it" : "them") + " for good. Refill left " + (bad == 1 ? "it" : "them") + " where " + (bad == 1 ? "it is." : "they are.")
                        : "Windows wouldn't let Refill recycle " + (bad == 1 ? "it" : "them") + ". " + (bad == 1 ? "It" : "They") + " may be open in another app" + (big > 0 ? ", or too big for the Recycle Bin." : "."), s);
                }, s);
            m.Sep(s);
            m.Item("Select all  (Ctrl+A)", dlList.SelectAll, s);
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
            var m = Menus.Make(s);
            m.Head(Clip(Path.GetFileName(sg.Path)), s);
            m.Item(row.Check ? "Don't recycle this one" : "Recycle this one", () => { row.Check = !row.Check; cleanList.Invalidate(); UpdateRecycleBtn(); }, s, true);
            if (Paths.Exists(sg.Path))
            {
                m.Item("Open", () => OpenPath(sg.Path), s);
                m.Item("Show in folder", () => ShowInFolder(sg.Path), s);
                m.Item("Copy path", () => CopyText(sg.Path), s);
            }
            m.Sep(s);
            m.Item("Tick all  (Ctrl+A)", () => { cleanList.SelectAll(); UpdateRecycleBtn(); }, s);
            m.Item("Untick all", () => { foreach (var r in cleanList.Rows.Where(r => !r.Header && r.Checkable)) r.Check = false; cleanList.Invalidate(); UpdateRecycleBtn(); }, s);
            m.Pop();
        }

        void LeftMenu(RowItem row)
        {
            var picked = leftList.Selected.Count > 1 ? leftList.Selected.ToList() : new List<RowItem> { row };
            var m = Menus.Make(s);
            if (picked.Count == 1 && row.Tag is LeftEntry e)
            {
                m.Head(Clip(Path.GetFileName(e.Path)), s);
                if (Paths.Exists(e.Path))
                {
                    m.Item("Sort it now", () => OnLeftAct(row, "sort"), s, true);
                    m.Item("Open", () => OnLeftAct(row, "open"), s);
                    m.Item("Show in folder", () => OnLeftAct(row, "show"), s);
                    m.Item("Copy", () => CopyFiles(new[] { e.Path }), s);
                    m.Item("Copy path", () => CopyText(e.Path), s);
                }
                m.Sep(s);
                m.Item("Never touch it", () => OnLeftAct(row, "never"), s);
            }
            else
            {
                var paths = picked.Select(r => r.Tag).OfType<LeftEntry>().Select(x => x.Path).Where(p => Paths.Exists(p)).ToList();
                m.Head(picked.Count + " selected", s);
                if (paths.Count > 0)
                {
                    m.Item("Copy " + paths.Count + (paths.Count == 1 ? " file" : " files"), () => CopyFiles(paths), s, true);
                    m.Item("Copy paths", () => CopyText(string.Join(Environment.NewLine, paths)), s);
                    m.Item("Show in folder", () => ShowInFolder(paths[0]), s);
                }
                m.Sep(s);
                m.Item("Select all  (Ctrl+A)", leftList.SelectAll, s);
            }
            m.Pop();
        }
    }
}
