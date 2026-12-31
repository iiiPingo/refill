using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // "Show what's inside": the files in an archive, without unpacking it. Open takes one out to look at; Extract does all.
    class ArchiveViewWindow : DarkDialog
    {
        const int Most = 20000;   // rows; past that the window says how many more there are
        readonly string archive;
        readonly SLabel about;
        readonly RowList list;
        readonly FlatBtn all, to, open;
        string password;
        bool busy, locked;

        public ArchiveWindow.Job Chosen { get; private set; }   // Extract was pressed: the job to run once this window has gone
        public Func<string, bool, string> AskPassword;           // tests
        public Action<string> Start = path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        public static string Root => Path.Combine(Path.GetTempPath(), "Refill-view");
        protected override bool Plain => true;

        public ArchiveViewWindow(string path, float s) : base("Archive", s, 500)
        {
            archive = ArchiveSet.First(path);
            Text = Path.GetFileName(archive);
            ShowInTaskbar = true; MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(560), S(500));
            var head = Controls.OfType<SLabel>().First();
            head.Text = Text; head.AutoSize = false; head.AutoEllipsis = true; head.Size = new Size(S(512), S(30));
            about = new SLabel { Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(52)), Size = new Size(S(512), S(22)), BackColor = Theme.Bg, AutoEllipsis = true, UseMnemonic = false, Text = "Looking inside..." };
            list = new RowList(s) { Location = new Point(S(16), S(82)), Size = new Size(S(528), S(352)), Empty = "Looking inside...", View = RowView.List };
            list.Act += (r, a) => { if (a == "open") OpenOne(r.Tag as string); };
            list.SelectionChanged += () => open.Enabled = list.Selected.Count == 1 && !busy;
            all = new FlatBtn("Extract", s, true) { Location = new Point(S(426), S(448)), Width = S(110) };
            to = new FlatBtn("Extract to...", s) { Location = new Point(S(296), S(448)), Width = S(120) };
            open = new FlatBtn("Open", s) { Location = new Point(S(24), S(448)), Width = S(100), Enabled = false };
            all.Click += (o, e) => Extract(null);
            to.Click += (o, e) => { string into = FolderPicker.Pick(this, "Extract to", Path.GetDirectoryName(archive)); if (into != null) Extract(into); };
            open.Click += (o, e) => OpenOne(list.Selected.FirstOrDefault()?.Tag as string);
            Controls.AddRange(new Control[] { about, list, all, to, open });
            Shown += (o, e) => { list.Focus(); Fill(); };
        }

        void Extract(string into)
        {
            var job = ArchiveWindow.ExtractJob(archive, into);
            if (password != null) { var run = job.Run; job.Run = (at, typed) => run(at, typed ?? password); }
            Chosen = job;
            DialogResult = DialogResult.OK;
            Close();
        }

        sealed class Listing
        {
            public List<(string name, long size)> Files = new List<(string name, long size)>();
            public int More;
            public long Total;
            public string Error;
            public bool NeedsPassword;
            public Shrink.Half Half;   // an unpack of it stopped halfway
        }

        static Listing Read(string archive, string password)
        {
            var got = new Listing();
            var half = Shrink.Look(archive);
            if (half?.Busy != null) { got.Error = char.ToUpperInvariant(half.Busy[0]) + half.Busy.Substring(1) + "."; return got; }
            if (half != null) { got.Half = half; return got; }
            string tool = Unpack.Tool();
            if (tool == null) { got.Error = "Nothing on this PC can open it. Installing 7-Zip fixes that."; return got; }
            if (!File.Exists(archive)) { got.Error = "The archive isn't there any more."; return got; }
            string gone = ArchiveSet.Missing(archive);
            if (gone != null) { got.Error = char.ToUpperInvariant(gone[0]) + gone.Substring(1) + " is missing."; return got; }
            string said = null, why = null;
            int code = Unpack.List(tool, archive, (n, size) =>
            {
                got.Total += Math.Max(0, size);
                if (got.Files.Count < Most) got.Files.Add((n, size)); else got.More++;
            }, password: Unpack.IsSevenZip(tool) ? password : null, said: o => said = o);
            if (code == 0) return got;
            got.Files.Clear(); got.Total = 0; got.More = 0;
            bool locked = Unpack.IsSevenZip(tool) && Unpack.Locked(said);
            if (!locked) Unpack.Peek(archive, out why);   // the reason in its own words
            got.NeedsPassword = locked || Unpack.IsSevenZip(tool) && why != null && why.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0;
            got.Error = got.NeedsPassword ? "It's locked with a password." : why ?? "Couldn't read it. It may be damaged.";
            return got;
        }

        void Fill(int tries = 0)
        {
            busy = true;
            string path = archive, typed = password;
            var ui = UiTasks.Here;
            Task.Run(() => Read(path, typed)).ContinueWith(t =>
            {
                if (IsDisposed) return;
                busy = false;
                var got = t.IsFaulted ? new Listing { Error = "Couldn't read it." } : t.Result;
                if (got.NeedsPassword && tries < 5)
                {
                    string next = Ask(typed != null);
                    if (next != null) { password = next; Fill(tries + 1); return; }
                }
                Show(got);
            }, ui);
        }

        void Show(Listing got)
        {
            locked = got.NeedsPassword;
            if (got.Error != null) { about.Text = got.Error; about.ForeColor = Theme.Red; list.Empty = ""; list.SetRows(new RowItem[0]); all.Enabled = to.Enabled = locked; return; }
            if (got.Half != null)
            {
                bool known = got.Half.Folder != null;
                about.Text = known ? "Unpacking it didn't finish. Carry on takes out the rest." : "Some files in it are empty. The others can still come out.";
                list.Empty = known ? "The files that are out are in \"" + Path.GetFileName(got.Half.Folder) + "\"." : "";
                list.SetRows(new RowItem[0]);
                all.Text = known ? "Carry on" : "Get the rest"; to.Enabled = !known;   // it goes on in the same folder
                return;
            }
            int n = got.Files.Count + got.More;
            about.Text = (n == 1 ? "1 file" : n + " files") + (got.Total > 0 ? ", " + Fmt.Bytes(got.Total) + " unpacked" : "") + (got.More > 0 ? ". Showing the first " + Most : "") + ". Double-click a file to open it.";
            list.Empty = "It's empty.";
            list.SetRows(got.Files.OrderBy(f => f.name, StringComparer.OrdinalIgnoreCase).Select(f => new RowItem
            {
                Title = f.name, Key = f.name, Tag = f.name, Compact = true, Right = f.size >= 0 ? Fmt.Bytes(f.size) : "",
                Glyph = Glyphs.Of(Classifier.ByExtension(f.name) ?? Kind.Other),
            }));
        }

        string Ask(bool wrong)
        {
            if (AskPassword != null) return AskPassword(Text, wrong);
            using (var d = new ArchivePasswordDialog(Text, wrong, s)) return d.ShowDialog(this) == DialogResult.OK ? d.Value : null;
        }

        // one file, out into Refill's own corner of the temp folder, read-only so a change is saved somewhere he picks
        void OpenOne(string entry, int tries = 0)
        {
            if (entry == null || busy) return;
            if (ClaudeGuard.IsProgram(entry) || ClaudeGuard.Runs(entry)) { about.ForeColor = Theme.Red; about.Text = (ClaudeGuard.IsProgram(entry) ? "That's a program" : "That kind of file can run things") + ". Extract the archive first if you trust it."; return; }
            busy = true; open.Enabled = false;
            about.ForeColor = Theme.Sub; about.Text = "Opening " + Path.GetFileName(entry) + "...";
            string path = archive, typed = password, folder = Path.Combine(Root, Guid.NewGuid().ToString("N").Substring(0, 8));
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                string made = Unpack.ExtractOne(path, entry, folder, out string error, typed);
                if (made != null) File.SetAttributes(made, File.GetAttributes(made) | FileAttributes.ReadOnly);
                return (made, error);
            }).ContinueWith(t =>
            {
                if (IsDisposed) return;
                busy = false; open.Enabled = list.Selected.Count == 1;
                var (made, error) = t.IsFaulted ? (null, "Couldn't take that file out.") : t.Result;
                if (made == null)
                {
                    if (error != null && error.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0 && tries < 5)
                    {
                        string next = Ask(typed != null);
                        if (next != null && !(typed != null && next == typed && tries >= 1)) { password = next; OpenOne(entry, tries + 1); return; }
                    }
                    about.ForeColor = Theme.Red; about.Text = error ?? "Couldn't take that file out."; return;
                }
                about.Text = "Opened " + Path.GetFileName(made) + ". It's a copy: the archive is as it was.";
                try { Start(made); }
                catch (Exception ex) { Log.Crash(ex); about.ForeColor = Theme.Red; about.Text = "Nothing on this PC opens that kind of file."; }
            }, ui);
        }

        // the copies opened on earlier days go again. Only ever Refill's own folder, and only files still as it left them
        public static void Sweep()
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (var dir in new DirectoryInfo(Root).GetDirectories())
                {
                    if (DateTime.UtcNow - dir.CreationTimeUtc < TimeSpan.FromDays(2)) continue;
                    foreach (var f in dir.GetFiles())
                        if ((f.Attributes & FileAttributes.ReadOnly) != 0) try { f.Attributes = FileAttributes.Normal; f.Delete(); } catch (Exception hid) { Log.Hidden(hid); }
                    try { dir.Delete(); } catch (Exception hid) { Log.Hidden(hid); }   // not empty: something of his is in it
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // tests
        public RowList ListForTest => list;
        public string AboutForTest => about.Text;
        public bool BusyForTest => busy;
        public void OpenForTest(string entry) => OpenOne(entry);
        public void ExtractForTest() => Extract(null);
    }
}
