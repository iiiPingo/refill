using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Organising: linked folders Refill may change, rules by size, age and type, course folders, flatten, rename many,
    // look inside a zip, and the progress box for big moves. The work itself is in FileOps, Organise and SmartRules.
    partial class MainWindow
    {
        FileOps ops;
        public FileOps Ops => ops ?? (ops = new FileOps(engine));

        // ------------------------------------------------------------ a file job, off the UI thread
        // Big ones (a copy to another drive) show a box with Pause and Cancel. done runs on the UI thread.
        public void FileJob(string title, Func<OpControl, OpResult> job, Action<OpResult> done = null)
        {
            if (busy) { DarkDialog.Tell(this, "Still working", "Wait for the last file job to finish, then try again.", s); return; }
            var control = new OpControl();
            OpResult result = null;
            OpDialog box = null;
            bool finished = false;
            var wait = new System.Windows.Forms.Timer { Interval = 800 };
            wait.Tick += (o, e) =>
            {
                if (finished) { wait.Stop(); return; }
                if (forTest || control.Total < 100L << 20) return;
                wait.Stop();
                using (box = new OpDialog(title, control, () => finished, s)) box.ShowDialog(this);
                box = null;
            };
            Work(() => { result = job(control); return null; }, error =>
            {
                finished = true;
                wait.Dispose();
                box?.Close();
                if (result == null) result = new OpResult { Errors = { error ?? "It didn't work." } };
                if (done != null) done(result); else Report(title, result);
                RefreshGallery();
            });
            wait.Start();
        }

        void Report(string title, OpResult r)
        {
            if (!r.Ok && !forTest) DarkDialog.Tell(this, title, Lines(r.Errors), s);
        }

        static string Lines(List<string> errors) =>
            string.Join("\n", errors.Distinct().Take(6)) + (errors.Distinct().Count() > 6 ? "\nand " + (errors.Distinct().Count() - 6) + " more" : "");

        // after a job he asked for: what happened, with Undo right there
        void Done(string what, OpResult r)
        {
            if (forTest) return;
            if (r.Paths.Count == 0) { Report("Nothing changed", r); return; }
            using (var d = new OrganisedBox(what + (r.Ok ? "" : "\n\n" + Lines(r.Errors)), s))
                if (d.ShowDialog(this) != DialogResult.Yes) return;
            FileJob("Undo", c => Ops.Undo(r.Batch));
        }

        static string Count(int n, string one) => n + " " + (n == 1 ? one : one + "s");

        public void UndoLastFileJob()
        {
            string batch = Ops.LastBatch();
            if (batch == null) { DarkDialog.Tell(this, "Nothing to undo", "No move, copy or delete of yours from the last day can be taken back.", s); return; }
            using (var d = new DarkConfirm("Undo?", "Takes back: " + Ops.Describe(batch) + ".", "Undo", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            FileJob("Undo", c => Ops.Undo(batch));
        }

        // ------------------------------------------------------------ linked folders Refill may change
        void SetOrganise(LinkedFolder lf, bool on)
        {
            if (on) st.OrganiseIds.Add(lf.Id); else st.OrganiseIds.Remove(lf.Id);
            Save(false);
        }

        void OrganiseMenu(LinkedFolder lf)
        {
            if (!st.OrganiseIds.Contains(lf.Id))
            {
                DarkDialog.Tell(this, lf.Label + " is look only", "Turn on \"Let Refill organise this\" below to sort, flatten or rename what is in it. Every change can be undone.", s);
                return;
            }
            if (!Directory.Exists(lf.Path)) { DarkDialog.Tell(this, "Not there", LinkedFolders.WhyMissing(lf.Path), s); return; }
            var menu = Menus.Make(s);
            menu.Head(lf.Label, s);
            menu.Item("Sort into course folders…", () => UniSort(lf.Path), s, true);
            menu.Item("Flatten this folder…", () => FlattenBox(lf.Path), s);
            menu.Item("Rename files…", () => RenameIn(lf.Path), s);
            if (Ops.LastBatch() != null) menu.Item("Undo the last change", UndoLastFileJob, s);
            menu.Pop();
        }

        // ------------------------------------------------------------ uni folders
        bool PickUniFolder(string start)
        {
            string f = FolderPicker.Pick(this, "Where should the course folders go?", st.UniFolder.Length > 0 ? st.UniFolder : start);
            if (f == null) return false;
            string problem = Uni.DestinationProblem(engine, Ops, f);
            if (problem != null) { DarkDialog.Tell(this, "Can't use that folder", problem, s); return false; }
            st.UniFolder = Paths.Full(f);
            Save(false);
            return true;
        }

        void UniSort(string source)
        {
            if (Uni.DestinationProblem(engine, Ops, st.UniFolder) != null && !PickUniFolder(source)) return;
            string uni = st.UniFolder;
            Task.Run(() => { var steps = Uni.Plan(st, source, uni, out var unsure); return (steps, unsure); }).ContinueWith(t =>
            {
                if (IsDisposed) return;
                if (t.IsFaulted) { Log.Crash(t.Exception); DarkDialog.Tell(this, "Couldn't look through it", "Refill couldn't read that folder.", s); return; }
                var steps = t.Result.steps;
                int skipped = Ask(t.Result.unsure, uni, steps);
                if (steps.Count == 0)
                {
                    DarkDialog.Tell(this, "Nothing to sort", "No files in " + Path.GetFileName(source) + " say which course they belong to" + (skipped > 0 ? ". " + Count(skipped, "file") + " stayed because the course isn't known." : "."), s);
                    return;
                }
                using (var d = new PlanDialog("Sort into course folders", "Into " + Short(uni) + ". Untick anything that should stay.", steps, "Move", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    var picked = d.Picked;
                    FileJob("Sorting course files", c => Organise.Apply(Ops, picked, c), r => Done("Moved " + Count(r.Paths.Count, "file") + " into course folders.", r));
                }
            }, UiTasks.Here);
        }

        // one question for each name it can't place (at most 6); returns how many files stayed unplaced
        int Ask(List<string> unsure, string uni, List<PlanStep> steps)
        {
            var groups = unsure.GroupBy(f => Engine.NamePattern(Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
            int asked = 0, left = 0;
            bool stop = false;
            foreach (var g in groups)
            {
                string course = null;
                if (!stop && asked < 6)
                {
                    asked++;
                    string names = Path.GetFileName(g.First()) + (g.Count() > 1 ? " and " + (g.Count() - 1) + " like it" : "");
                    using (var d = new DarkInput("Which course?", names + ". Type a course like CSCI 211, or Skip.", "", "Next", s))
                    {
                        // Skip leaves this one; an empty answer does too
                        if (d.ShowDialog(this) == DialogResult.OK) course = Uni.CleanCourse(d.Value);
                        else stop = d.Value.Length == 0;
                    }
                }
                if (course == null) { left += g.Count(); continue; }
                if (Uni.Remember(st, g.Key, course)) Save(false);
                steps.AddRange(g.Select(f => Uni.StepFor(f, course, uni)).Where(x => x != null));
            }
            return left;
        }

        // ------------------------------------------------------------ flatten
        void FlattenBox(string folder)
        {
            Task.Run(() => Organise.Flatten(folder)).ContinueWith(t =>
            {
                if (IsDisposed) return;
                if (t.IsFaulted || t.Result.Count == 0) { DarkDialog.Tell(this, "Nothing to flatten", "There are no files in folders inside " + Path.GetFileName(folder) + " that Refill would move. Folders with programs or code projects are left as they are.", s); return; }
                using (var d = new PlanDialog("Flatten " + Path.GetFileName(folder), "These move up into it. Folders left empty are removed.", t.Result, "Move", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    var picked = d.Picked;
                    FileJob("Flattening", c => Organise.Apply(Ops, picked, c, folder), r => Done("Moved " + Count(r.Paths.Count, "file") + " up into " + Path.GetFileName(folder) + ".", r));
                }
            }, UiTasks.Here);
        }

        // ------------------------------------------------------------ rename many
        void RenameIn(string folder)
        {
            string f = FolderPicker.Pick(this, "Rename files in", folder);
            if (f == null) return;
            if (!Ops.MayPutInto(f, out string why)) { DarkDialog.Tell(this, "Can't rename there", why, s); return; }
            var files = new DirectoryInfo(f).GetFiles().Where(x => (x.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !Classifier.IsPartial(x.Name))
                .Select(x => new PlanStep { From = x.FullName, Label = x.Name }).ToList();
            if (files.Count == 0) { DarkDialog.Tell(this, "No files", "There are no files directly in that folder.", s); return; }
            using (var d = new PlanDialog("Which files?", Short(f), files, "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                BulkRenameBox(d.Picked.Select(x => x.From).ToList());
            }
        }

        public void BulkRenameBox(List<string> paths)
        {
            if (paths == null || paths.Count == 0) return;
            using (var d = new RenameManyDialog(paths, s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var steps = d.Steps;
                FileJob("Renaming", c => Organise.Rename(Ops, steps), r => Done("Renamed " + Count(r.Paths.Count, "file") + ".", r));
            }
        }

        // ------------------------------------------------------------ look inside a zip
        public void ZipBox(string archive)
        {
            Task.Run(() => { var l = Unpack.Peek(archive, out string err); return (list: l, err); }).ContinueWith(t =>
            {
                if (IsDisposed) return;
                if (forTest) return;
                if (t.IsFaulted || t.Result.err != null) { DarkDialog.Tell(this, "Inside " + Path.GetFileName(archive), t.IsFaulted ? "Couldn't read it." : t.Result.err, s); return; }
                var files = t.Result.list;
                if (files.Count == 0) { DarkDialog.Tell(this, "Inside " + Path.GetFileName(archive), "It's empty.", s); return; }
                string folder = Path.GetDirectoryName(Path.GetFullPath(archive));
                using (var d = new ZipDialog(Path.GetFileName(archive), files, s))
                {
                    var answer = d.ShowDialog(this);
                    if (answer != DialogResult.OK && answer != DialogResult.Yes) return;
                    if (!Ops.MayPutInto(folder, out string why)) { DarkDialog.Tell(this, "Can't unpack here", why, s); return; }
                    if (answer == DialogResult.Yes)
                        FileJob("Extracting", c =>
                        {
                            string made = Unpack.Run(archive, out string error);
                            return made == null ? new OpResult { Errors = { error } } : Ops.Created(new[] { made });
                        }, r => Done("Extracted into " + (r.Paths.Count > 0 ? Path.GetFileName(r.Paths[0]) : "a folder") + ".", r));
                    else
                    {
                        var names = d.Picked;
                        FileJob("Taking files out", c =>
                        {
                            var got = new List<string>(); var errors = new List<string>();
                            foreach (var n in names)
                            {
                                var file = Unpack.ExtractOne(archive, n, folder, out string error);
                                if (file != null) got.Add(file); else errors.Add(n + ": " + error);
                            }
                            var r = Ops.Created(got);
                            r.Errors.AddRange(errors);
                            return r;
                        }, r => Done("Took out " + Count(r.Paths.Count, "file") + ".", r));
                    }
                }
            }, UiTasks.Here);
        }

        // ------------------------------------------------------------ the Rules page rows
        const string SmartAdd = "smart-add", UniRow = "uni-sort";

        void AddOrganiseRows(List<RowItem> rows)
        {
            rows.Add(new RowItem { Header = true, Title = "By size, age and type", Right = st.SmartRules.Count == 0 ? "" : Count(st.SmartRules.Count, "rule") });
            foreach (var r in st.SmartRules)
                rows.Add(new RowItem
                {
                    Tag = r, Glyph = Glyphs.Of(r.Kind == Kind.Custom && st.FindCustom(r.Custom) == null ? Kind.Other : r.Kind),
                    Title = r.Describe(),
                    Sub = "go to " + RuleTarget(new Rule { Kind = r.Kind, Custom = r.Custom }) + (r.Dates == "year" ? ", in folders by year" : r.Dates == "month" ? ", in folders by year and month" : ""),
                    Buttons = { ("edit", Glyphs.Edit, "Change"), ("remove", Glyphs.Remove, "Remove") },
                });
            rows.Add(new RowItem { Tag = SmartAdd, Glyph = Glyphs.Rules, Title = "Add a size, age or type rule", Sub = "Such as videos over 1 GB, filed by year and month", Buttons = { ("add", Glyphs.Add, "Add") } });

            rows.Add(new RowItem { Header = true, Title = "Uni folders" });
            rows.Add(new RowItem
            {
                Tag = UniRow, Glyph = Glyphs.Folder, Title = "Sort uni files into course folders",
                Sub = st.UniFolder.Length == 0 ? "Lectures, Assignments and Readings for each course, with a preview first" : "Course folders are in " + Short(st.UniFolder),
                Buttons = { ("sort", Glyphs.Move, "Sort"), ("folder", Glyphs.Folder, "Change the folder") },
            });
        }

        // true when the row was one of ours
        bool OrganiseRuleAct(RowItem it, string act)
        {
            if (it.Tag as string == SmartAdd) { EditSmartRule(null); return true; }
            if (it.Tag as string == UniRow)
            {
                if (act == "folder") { if (PickUniFolder(st.TargetDir(Kind.Documents))) RefreshRules(); return true; }
                if (act == "undo") { UndoLastFileJob(); return true; }
                string from = FolderPicker.Pick(this, "Sort the uni files in", st.TargetDir(Kind.Documents));
                if (from != null) { UniSort(from); RefreshRules(); }
                return true;
            }
            if (!(it.Tag is SmartRule r)) return false;
            if (act == "remove") { st.SmartRules.Remove(r); Save(); RefreshRules(); }
            else if (act == "edit" || act == "open") EditSmartRule(r);
            return true;
        }

        void EditSmartRule(SmartRule old)
        {
            using (var d = new SmartRuleDialog(old, s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var made = d.Rule;
                TargetMenu("Send them to", (kind, custom) =>
                {
                    made.Kind = kind; made.Custom = custom;
                    int at = old == null ? -1 : st.SmartRules.IndexOf(old);
                    if (at >= 0) st.SmartRules[at] = made; else st.SmartRules.Add(made);
                    Save();
                    RefreshRules();
                }, false);
            }
        }
    }

    // ---------------------------------------------------------------- the boxes
    // "Done", with Undo beside it. Escape keeps the change.
    class OrganisedBox : DarkDialog
    {
        public OrganisedBox(string text, float s) : base("Done", s, 250)
        {
            Controls.Add(new SLabel { Text = text, Font = Theme.Ui(10f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(24), S(58)), Size = new Size(S(412), S(128)), UseMnemonic = false });
            var ok = new FlatBtn("OK", s, true) { Location = new Point(S(460 - 24 - 130), S(196)), Width = S(130) };
            ok.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
            var undo = new FlatBtn("Undo", s) { Location = new Point(S(460 - 24 - 130 - 10 - 110), S(196)), Width = S(110) };
            undo.Click += (o, e) => { DialogResult = DialogResult.Yes; Close(); };
            Controls.Add(ok); Controls.Add(undo);
        }
    }

    // a preview of what will move, each line with a tick
    class PlanDialog : DarkDialog
    {
        readonly CheckRows rows;
        readonly List<PlanStep> steps;
        public List<PlanStep> Picked => rows.Items.Where(i => i.On).Select(i => steps[i.Index]).ToList();

        public PlanDialog(string title, string sub, List<PlanStep> steps, string yes, float s) : base(title, s, 492)
        {
            this.steps = steps;
            Controls.Add(new SLabel { Text = sub, Font = Theme.Ui(9.5f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(24), S(54)), Size = new Size(S(412), S(22)), AutoEllipsis = true, UseMnemonic = false });
            rows = new CheckRows(s) { Location = new Point(S(24), S(84)), Size = new Size(S(412), S(290)) };
            for (int i = 0; i < steps.Count; i++) rows.Items.Add(new CheckRows.Item { Index = i, Text = steps[i].Label, On = true });
            Controls.Add(rows);
            var all = new FlatBtn("All", s) { Location = new Point(S(24), S(386)), Width = S(70) };
            all.Click += (o, e) => { foreach (var i in rows.Items) i.On = true; rows.Invalidate(); };
            var none = new FlatBtn("None", s) { Location = new Point(S(102), S(386)), Width = S(70) };
            none.Click += (o, e) => { foreach (var i in rows.Items) i.On = false; rows.Invalidate(); };
            Controls.Add(all); Controls.Add(none);
            Buttons(yes, "Cancel", S(440));
            FormClosing += (o, e) => { if (DialogResult == DialogResult.OK && !rows.Items.Any(i => i.On)) e.Cancel = true; };
        }
    }

    // what's inside an archive: tick files to take out, or extract everything
    class ZipDialog : DarkDialog
    {
        readonly CheckRows rows;
        readonly List<(string name, long size)> files;
        public List<string> Picked => rows.Items.Where(i => i.On).Select(i => files[i.Index].name).ToList();

        public ZipDialog(string archive, List<(string name, long size)> files, float s) : base("Inside the archive", s, 492)
        {
            this.files = files;
            Controls.Add(new SLabel { Text = archive + (files.Count > 2000 ? "  (first 2000 of " + files.Count + ")" : ""), Font = Theme.Ui(9.5f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(24), S(54)), Size = new Size(S(412), S(22)), AutoEllipsis = true, UseMnemonic = false });
            rows = new CheckRows(s) { Location = new Point(S(24), S(84)), Size = new Size(S(412), S(334)) };
            for (int i = 0; i < Math.Min(2000, files.Count); i++) rows.Items.Add(new CheckRows.Item { Index = i, Text = files[i].name, Right = files[i].size >= 0 ? Fmt.Bytes(files[i].size) : "" });
            Controls.Add(rows);
            var all = new FlatBtn("Extract here", s) { Location = new Point(S(24), S(440)), Width = S(130) };
            all.Click += (o, e) => { DialogResult = DialogResult.Yes; Close(); };
            Controls.Add(all);
            Buttons("Take out", "Close", S(440));
            FormClosing += (o, e) => { if (DialogResult == DialogResult.OK && !rows.Items.Any(i => i.On)) e.Cancel = true; };
        }
    }

    // many names from one pattern, with the result shown as it is typed
    class RenameManyDialog : DarkDialog
    {
        public List<PlanStep> Steps = new List<PlanStep>();

        public RenameManyDialog(List<string> paths, float s) : base("Rename " + paths.Count + (paths.Count == 1 ? " file" : " files"), s, 430)
        {
            Controls.Add(new SLabel { Text = "{n} is a number, {date} the file's date, {name} its old name. Endings stay.", Font = Theme.Ui(9f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(24), S(54)), Size = new Size(S(412), S(22)), UseMnemonic = false });
            var pattern = new DarkBox(s) { Location = new Point(S(24), S(82)), Size = new Size(S(322), S(36)) };
            var from = new DarkBox(s) { Location = new Point(S(356), S(82)), Size = new Size(S(80), S(36)) };
            pattern.Box.Text = "{name}";
            from.Box.Text = "1";
            var preview = new SLabel { Font = Theme.Ui(9f), ForeColor = Theme.Text, BackColor = Theme.Bg, Location = new Point(S(24), S(132)), Size = new Size(S(412), S(232)), UseMnemonic = false };
            Controls.Add(pattern); Controls.Add(from); Controls.Add(preview);
            Buttons("Rename", "Cancel", S(380));
            void Show()
            {
                int.TryParse(from.Box.Text, out int start);
                Steps = Organise.RenamePlan(paths, pattern.Box.Text, Math.Max(0, Math.Min(1000000, start)), out string error);
                preview.ForeColor = error == null ? Theme.Text : Theme.Red;
                preview.Text = error ?? string.Join("\n", Steps.Take(11).Select(x => x.Label)) + (Steps.Count > 11 ? "\nand " + (Steps.Count - 11) + " more" : "");
            }
            pattern.Box.TextChanged += (o, e) => Show();
            from.Box.TextChanged += (o, e) => Show();
            FormClosing += (o, e) => { if (DialogResult == DialogResult.OK && Steps.Count == 0) e.Cancel = true; };
            Shown += (o, e) => { pattern.Box.Focus(); pattern.Box.SelectAll(); };
            Show();
        }
    }

    // a rule by size, age and type: which files, then (after Next) where they go
    class SmartRuleDialog : DarkDialog
    {
        public SmartRule Rule;
        static readonly string[] DateChoices = { "", "year", "month" };

        public SmartRuleDialog(SmartRule old, float s) : base(old == null ? "New rule" : "Change rule", s, 500)
        {
            Label Say(string text, int x, int y, int w) { var l = new SLabel { Text = text, Font = Theme.Ui(9f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(x), S(y)), Size = new Size(S(w), S(20)), UseMnemonic = false }; Controls.Add(l); return l; }
            DarkBox Field(string text, int x, int y, int w, string value) { Say(text, x, y, w); var b = new DarkBox(s) { Location = new Point(S(x), S(y + 22)), Size = new Size(S(w), S(36)) }; b.Box.Text = value ?? ""; Controls.Add(b); return b; }
            string Mb(long n) => n <= 0 ? "" : n % (1L << 30) == 0 ? (n >> 30) + " GB" : Math.Round(n / 1048576.0, 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " MB";

            var types = Field("Which files: videos, images, audio, documents, archives, .iso (empty: any)", 24, 54, 412, old?.Only);
            var min = Field("Bigger than, like 500 MB", 24, 120, 200, Mb(old?.MinBytes ?? 0));
            var max = Field("Smaller than", 236, 120, 200, Mb(old?.MaxBytes ?? 0));
            var age = Field("Older than, in days", 24, 186, 200, old != null && old.OlderDays > 0 ? old.OlderDays.ToString() : "");
            var site = Field("From website", 236, 186, 200, old?.Site);
            var name = Field("Name like, such as Lecture*", 24, 252, 412, old?.Name);
            Say("Folders by date, such as 2026 and December inside it", 24, 320, 412);
            var dates = new Segmented(s, "None", "Year", "Year and month") { Location = new Point(S(24), S(344)) };
            dates.Index = Math.Max(0, Array.IndexOf(DateChoices, old?.Dates ?? ""));
            Controls.Add(dates);
            var note = new SLabel { Text = "Age counts from a file's last change, so an age rule mostly matters for Sort this folder now.", Font = Theme.Ui(8.75f), ForeColor = Theme.Dim, BackColor = Theme.Bg, Location = new Point(S(24), S(386)), Size = new Size(S(412), S(52)), UseMnemonic = false };
            Controls.Add(note);
            Buttons("Next", "Cancel", S(448));
            FormClosing += (o, e) =>
            {
                if (DialogResult != DialogResult.OK) return;
                long lo = SmartRule.ParseSize(min.Box.Text), hi = SmartRule.ParseSize(max.Box.Text);
                string a = age.Box.Text.Trim();
                int days = 0;
                var r = new SmartRule
                {
                    Only = SmartRule.CleanTypes(types.Box.Text), MinBytes = lo, MaxBytes = hi, Dates = DateChoices[dates.Index],
                    Name = name.Box.Text.Trim().Replace("|", "").Replace("\\", ""), Site = site.Box.Text.Trim(),
                };
                if (r.Site.Length > 0) r.Site = Zone.HostOf(r.Site.Contains("://") ? r.Site : "https://" + r.Site) ?? r.Site;
                string error = lo < 0 || hi < 0 ? "Write sizes like 500 MB or 2 GB."
                    : a.Length > 0 && (!int.TryParse(a, out days) || days < 1) ? "Write the age as a number of days."
                    : lo > 0 && hi > 0 && lo > hi ? "\"Bigger than\" is above \"Smaller than\", so nothing could match."
                    : r.Only.Length == 0 && lo == 0 && hi == 0 && days == 0 && r.Name.Length == 0 && r.Site.Length == 0 ? "Say which files: a type, size, age, name or website." : null;
                if (error != null) { e.Cancel = true; DialogResult = DialogResult.None; note.ForeColor = Theme.Red; note.Text = error; return; }
                r.OlderDays = days;
                Rule = r;
            };
        }
    }

    // a big copy or move: what it is on, how far, Pause and Cancel. It closes by itself; the close box doesn't stop the work.
    class OpDialog : DarkDialog
    {
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 200 };

        public OpDialog(string title, OpControl control, Func<bool> finished, float s) : base(title, s, 200)
        {
            var what = new SLabel { Font = Theme.Ui(9.5f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(24), S(58)), Size = new Size(S(412), S(22)), AutoEllipsis = true, UseMnemonic = false };
            var far = new SLabel { Font = Theme.UiSemi(10f), ForeColor = Theme.Text, BackColor = Theme.Bg, Location = new Point(S(24), S(88)), Size = new Size(S(412), S(24)), UseMnemonic = false };
            var pause = new FlatBtn("Pause", s, true) { Location = new Point(S(460 - 24 - 130), S(146)), Width = S(130) };
            var cancel = new FlatBtn("Cancel", s) { Location = new Point(S(460 - 24 - 130 - 10 - 110), S(146)), Width = S(110) };
            pause.Click += (o, e) => { if (control.Paused) control.Resume(); else control.Pause(); pause.Text = control.Paused ? "Resume" : "Pause"; pause.Invalidate(); };
            cancel.Click += (o, e) => { control.Cancel(); cancel.Enabled = false; pause.Enabled = false; };
            Controls.Add(what); Controls.Add(far); Controls.Add(pause); Controls.Add(cancel);
            tick.Tick += (o, e) =>
            {
                if (finished()) { Close(); return; }
                what.Text = control.Cancelled ? "Stopping…" : control.Current;
                long total = Math.Max(1, control.Total), done = Math.Min(control.Done, total);
                far.Text = Fmt.Bytes(done) + " of " + Fmt.Bytes(total) + "  ·  " + done * 100 / total + "%" + (control.Paused ? "  ·  paused" : "");
            };
            FormClosing += (o, e) => { if (!finished() && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; DialogResult = DialogResult.None; } };
            Shown += (o, e) => tick.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tick.Dispose();
            base.Dispose(disposing);
        }
    }
}
