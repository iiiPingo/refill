using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Smart groups on the Folders page: the files that need an answer, a card for each group, and a place to drop examples
    partial class MainWindow
    {
        GroupGrid groupGrid; AskCard askCard; bool askOpen; string groupsSeen = "";
        public GroupGrid GroupsForTest => groupGrid; public AskCard AskForTest => askCard;
        public Action<GroupDialog> GroupDialogForTest;   // tests: does what he would, instead of a window that waits

        void GroupsCard(PageKit k)
        {
            Groups.SeeHomes(x => engine.GroupFolderProblem(x) == null);
            groupsSeen = Groups.Stamp();
            var data = Groups.Load();
            var asks = Groups.Asks();
            k.Section("Groups");
            k.Aside(k.Button("New group", PickExamples), false);
            askCard = null;
            if (asks.Count > 0)
            {
                askCard = new AskCard(s, asks, id => data.ById(id), askOpen, a => data.List.Any(g => !a.Guesses.Contains(g.Id)))
                {
                    Answer = AnswerAsk, Show = a => { if (File.Exists(a.Path)) ShowInFolder(a.Path); }, OpenChanged = on => askOpen = on,
                    Others = (a, by) => { var m = Menus.Make(s); foreach (var g in data.List.Where(g => !a.Guesses.Contains(g.Id))) { var to = g; m.Item(g.Name, () => AnswerAsk(a, to), s); } m.Show(by, new Point(0, by.Height)); },
                };
                k.Wide(askCard);
            }
            else askOpen = false;
            groupGrid = new GroupGrid(s, data.List.ToList()) { Make = PickExamples, Change = ChangeGroup, More = g => { var m = GroupMenu(g); m.Pop(); } };
            k.Wide(groupGrid);
            CountGroups();
        }

        // files in the whole folder: a class has Assignments, Lectures and Readings inside
        void CountGroups()
        {
            var grid = groupGrid; var dirs = grid.Items.Select(g => g.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (dirs.Count == 0) return;
            Dictionary<string, int> found = null;
            Task.Run(() => { try { found = dirs.ToDictionary(d => d, d => Directory.Exists(d) ? Organise.Files(d).Take(9999).Count() : 0, StringComparer.OrdinalIgnoreCase); } catch (Exception ex) { Log.Crash(ex); } })
                .ContinueWith(_ => { if (found == null || grid.IsDisposed) return; foreach (var kv in found) grid.Counts[kv.Key] = kv.Value; grid.Invalidate(); }, UiTasks.Here);
        }

        // another Refill process learned something, or has a new question
        void LookAtGroups()
        {
            if (foldersPage == null || busy || Groups.Stamp() == groupsSeen) return;
            if (page == PFolders) RebuildFolders(); else foldersDirty = true;
        }

        void AnswerAsk(AskItem a, Group g)
        {
            MoveRecord to = null;
            Work(() => engine.Answer(a.Path, g, out to), err =>
            {
                LookAtGroups();
                if (err != null) DarkDialog.Tell(this, "Couldn't move it", err, s);
                else if (to != null) NoteMoved(to.Batch, "Moved to " + g.Name, null, g.Name);
            });
        }

        // ------------------------------------------------------------ making and changing
        void PickExamples()
        {
            using (var d = new OpenFileDialog { Title = "Pick a few files that belong together", Multiselect = true, CheckFileExists = true, InitialDirectory = SetUp ? st.FilesRoot : Paths.Downloads })
                if (d.ShowDialog(this) == DialogResult.OK) NewGroup(d.FileNames);
        }
        public void NewGroup(IEnumerable<string> files)
        {
            var some = files.Where(File.Exists).ToList();
            if (some.Count == 0) { Say("Folders can't be examples. Drop the files in it."); return; }
            GroupWindow(new GroupDialog(engine, null, ct => engine.Propose(some, ct), s));
        }
        void ChangeGroup(Group shown)
        {
            // a copy straight from the file: the watcher may have learned something since, and Cancel changes nothing
            Group g = null;
            try { g = Groups.Parse(DataFile.ReadText(Groups.File_)).ById(shown.Id); } catch (Exception ex) { Log.Write("groups: " + ex.Message); }
            if (g == null) { RebuildFolders(); return; }
            GroupWindow(new GroupDialog(engine, g, null, s));
        }
        void GroupWindow(GroupDialog d)
        {
            using (d)
            {
                bool ok;
                if (GroupDialogForTest != null) { d.StartPosition = FormStartPosition.Manual; d.Location = new Point(-20000, 0); d.Show(this); GroupDialogForTest(d); ok = d.DialogResult == DialogResult.OK; }
                else ok = d.ShowDialog(this) == DialogResult.OK;
                if (!ok) return;
                var g = d.Group;
                var move = d.Chosen.Select(x => x.From).Concat(d.Bring ? d.Files : new List<string>()).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(f => !Paths.Under(f, g.Folder)).Select(f => new PlanStep { From = f, Folder = engine.GroupTarget(g, f), Label = Path.GetFileName(f) }).ToList();
                Native.TellChanged(); RebuildFolders();
                if (move.Count == 0) return;
                FileJobHere("Move", c => Organise.Apply(Ops, move, c, null, true), r =>
                {
                    BigChanged(); RebuildFolders();
                    string text = r.Paths.Count == 0 ? string.Join(" ", r.Errors.Distinct().Take(2)) : "Moved " + Many(r.Paths.Count) + " to " + g.Name + (r.Ok ? "" : ", " + (move.Count - r.Paths.Count) + " stayed");
                    if (text.Length > 0) NoteMoved(r.Paths.Count > 0 ? r.Batch : null, text, null, g.Name);
                });
            }
        }

        public ToolStripDropDown GroupMenu(Group g)
        {
            var m = Menus.Make(s);
            m.Head(Clip(g.Name), s);
            m.Item("Open folder", () => { if (Directory.Exists(g.Folder)) OpenPath(g.Folder); else if (Groups.Lost(g)) DarkDialog.Tell(this, "Its folder is gone", Groups.LostWhy(g), s); else DarkDialog.Tell(this, "No folder yet", "It is made when the first file goes there.", s); }, s);
            m.Item("Change\u2026", () => ChangeGroup(g), s);
            m.Item("Move files here\u2026", () =>
            {
                using (var d = new OpenFileDialog { Title = "Move files to " + g.Name, Multiselect = true, CheckFileExists = true, InitialDirectory = SetUp ? st.FilesRoot : Paths.Downloads })
                    if (d.ShowDialog(this) == DialogResult.OK) IntoGroup(d.FileNames.ToList(), g);
            }, s);
            if (g.Signs.Count > 0)
            {
                var forget = m.Sub("Forget", s).DropDown;
                foreach (var x in g.Signs.OrderBy(x => x.Kind).Take(25)) { var one = x; forget.Item(one.Label + (one.Pending ? "  (seen once)" : ""), () => { Groups.Forget(g.Id, one); Native.TellChanged(); RebuildFolders(); }, s); }
            }
            m.Item("Remove group", () => RemoveGroup(g), s);
            return m;
        }
        void RemoveGroup(Group g)
        {
            using (var d = new DarkConfirm("Remove " + Clip(g.Name) + "?", "Refill forgets what it learned. The folder and its files stay where they are.", "Remove", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            Groups.Change(x => x.List.RemoveAll(y => y.Id == g.Id) > 0);
            Native.TellChanged(); RebuildFolders();
        }

        // his own files into a group: they move, and it learns from them
        void IntoGroup(List<string> files, Group g)
        {
            Groups.SeeHomes(x => engine.GroupFolderProblem(x) == null); g = Groups.Load().ById(g.Id) ?? g;
            if ((Groups.Lost(g) ? Groups.LostWhy(g) : engine.GroupFolderProblem(g.Folder)) is string no) { DarkDialog.Tell(this, "Can't move them there", no, s); return; }
            foreach (var f in files) if (!Ops.MayChange(f, out var why)) { Say(why); return; }
            FileJobHere("Move", c => Organise.Apply(Ops, files.Select(f => new PlanStep { From = f, Folder = File.Exists(f) ? engine.GroupTarget(g, f) : g.Folder }), c, null, true), r =>
            {
                BigChanged(); RebuildFolders();
                string text = r.Paths.Count == 0 ? string.Join(" ", r.Errors.Distinct().Take(2)) : "Moved " + Many(r.Paths.Count) + " to " + g.Name + (r.Ok ? "" : ", " + (files.Count - r.Paths.Count) + " stayed");
                if (text.Length > 0) NoteMoved(r.Paths.Count > 0 ? r.Batch : null, text, null, g.Name);
            });
        }

        // ------------------------------------------------------------ files dropped on the cards
        // true: the drag is over a group or the dashed card, so nothing else (Drop to sort) takes it
        bool GroupDrag(DragEventArgs e, out DragDropEffects effect, out int on)
        {
            effect = DragDropEffects.None; on = -1;
            var grid = groupGrid;
            if (page != PFolders || grid == null || grid.IsDisposed || !grid.Visible) return false;
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && foldersPage.RectangleToScreen(foldersPage.ClientRectangle).Contains(e.X, e.Y)) on = grid.Hit(grid.PointToClient(new Point(e.X, e.Y)));
            grid.DropOn = on;
            if (on < 0) return false;
            bool make = on == grid.Items.Count;
            // making a group only looks at them
            effect = make ? ((e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : e.AllowedEffect & DragDropEffects.Move) : e.AllowedEffect & DragDropEffects.Move;
            WatchDrag();
            if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); }
            banner.Say(make ? "Make a group from these" : "Move to " + grid.Items[on].Name, 0, PointToClient(new Point(e.X, e.Y)));
            return true;
        }
        public void DropOnGroupsForTest(DragEventArgs e) { OnDragEnter(this, e); OnDragDrop(this, e); }
        void GroupDragEnd() { if (groupGrid != null && !groupGrid.IsDisposed) groupGrid.DropOn = -1; }
        bool GroupDrop(DragEventArgs e)
        {
            if (!GroupDrag(e, out var effect, out int on)) return false;
            e.Effect = DragDropEffects.None;   // Refill does it itself, so the source must not delete anything
            if (effect == DragDropEffects.None) return true;
            var files = FileActions.FilesOn(e.Data);
            var g = on < groupGrid.Items.Count ? groupGrid.Items[on] : null;
            void Do() { if (g == null) NewGroup(files); else if (files.Count > 0) IntoGroup(files, g); }
            if (forTest) Do(); else BeginInvoke((Action)Do);
            return true;
        }

        // ------------------------------------------------------------ "Wrong place?" in History
        void WrongPlaceItems(ToolStrip m, MoveRecord one)
        {
            var now = Engine.GroupOf(one);
            if (now == null) return;
            var sub = m.Sub("Wrong place?", s).DropDown;
            foreach (var g in Groups.Load().List.Where(g => g.Id != now.Id).Take(20)) { var to = g; sub.Item(g.Name, () => WrongPlace(one, to), s); }
            sub.Item("Not in a group", () => WrongPlace(one, null), s);
        }
        void WrongPlace(MoveRecord m, Group g)
        {
            MoveRecord to = null;
            Work(() => engine.WrongPlace(m, g, out to), err =>
            {
                LookAtGroups();
                if (err != null) { DarkDialog.Tell(this, "Couldn't move it", err, s); return; }
                string label = g?.Name ?? (to == null ? "" : Path.GetFileName(Path.GetDirectoryName(to.To)));
                NoteMoved(to?.Batch, to == null ? "Put back where it was" : "Moved to " + label, null, label);
            });
        }
    }
}
