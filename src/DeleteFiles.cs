using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // What "Delete file" is about to do, worked out before anything is asked or touched
    sealed class DeletePlan
    {
        public List<string> Go = new List<string>();                                 // to the Recycle Bin after a yes
        public List<(string path, string why)> Important = new List<(string, string)>();   // those of Go that get the stronger question
        public List<(string path, string why)> Stay = new List<(string, string)>();   // refused, and why
        public int Online;                                                           // files of Go that OneDrive keeps a copy of
        public int Folders, Inside;                                                  // folders among Go, and the files in them

        public string StayLines() => string.Join("\n", Stay.Take(6).Select(x => Path.GetFileName(x.path.TrimEnd('\\', '/')) + ": " + x.why))
            + (Stay.Count > 6 ? "\nand " + (Stay.Count - 6) + " more" : "");
    }

    // Many files together can overfill the Recycle Bin although each fits, and Windows then erases the oldest for good. One of
    // these goes along with a batch and says yes only to what still fits beside what is in the bin.
    sealed class BinRoom
    {
        readonly Dictionary<string, long> room = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);   // drive -> bytes left

        public bool Fits(string path, long size = -1)
        {
            var test = DeleteFiles.RoomForTest;
            if (test == null && Environment.OSVersion.Platform != PlatformID.Win32NT) return true;
            try
            {
                string drive = Path.GetPathRoot(Path.GetFullPath(path));
                if (!room.TryGetValue(drive, out long left))
                {
                    left = test != null ? test(drive) : Native.RecycleBinRoom(path);
                    if (left != long.MaxValue && test == null) left = Math.Max(0, left - DiskClean.BinBytes(drive));
                    room[drive] = left;
                }
                if (left == long.MaxValue) return true;
                if (size < 0) size = Directory.Exists(path) ? FileOps.WholeSize(path) : new FileInfo(path).Length;
                if (size < 0) return false;   // part of the folder can't be read: not sure it fits
                if (size > left) return false;
                room[drive] = left - size;
                return true;
            }
            catch (Exception hid) { Log.Hidden(hid); return !Paths.Exists(path); }   // can't tell: it stays, rather than be gone for good
        }
    }

    // The one way every menu deletes: to the Recycle Bin only, in History so Undo brings it back, one short question, a
    // stronger one with the full path for important places, and never from Windows or a program folder.
    static class DeleteFiles
    {
        // tests answer the question here instead of a box
        public static Func<DeletePlan, bool> AnswerForTest;

        static string Folder(Environment.SpecialFolder f)
        {
            try { return Environment.GetFolderPath(f) ?? ""; } catch { return ""; }
        }
        static bool In(string path, string root) => !string.IsNullOrEmpty(root) && Paths.Under(path, root);

        // Windows, programs, drives and the user's own top folders: never deleted from a menu
        static string SystemPlace(string path)
        {
            string full = Paths.Full(path).TrimEnd('\\', '/');
            if (full.Length == 0 || string.Equals(Path.GetPathRoot(Paths.Full(path)).TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase)) return "That is a whole drive.";
            foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
                if (In(path, Folder(f))) return "Windows and program files stay.";
            string temp = Path.GetTempPath();
            foreach (var f in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
                if (In(path, Folder(f)) && !(In(path, temp) && !Paths.Same(path, temp))) return "Programs keep their files there.";
            if (Paths.Under(Application.ExecutablePath, path)) return "Refill runs from there.";
            foreach (var f in new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                                      Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos })
            {
                string top = Folder(f);
                if (top.Length > 0 && Directory.Exists(path) && Paths.Under(top, path)) return "That is one of your main folders.";
            }
            return null;
        }

        // why it can't be deleted at all, or null
        public static string Refusal(FileOps ops, string path)
        {
            if (string.IsNullOrEmpty(path) || !Paths.Exists(path)) return "It isn't there anymore.";
            string system = SystemPlace(path);
            if (system != null) return system;
            if (!ops.MayChange(path, true, out string why)) return why;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT && !Native.CanRecycle(path))
                return "This drive has no Recycle Bin, so Windows would delete it for good.";
            if (FileOps.OnlineOnly(path)) return FileOps.OnlineWhy(path);
            if (!Native.FitsRecycleBin(path, out bool unread)) return unread ? Native.UnreadWhy : "It's too big for the Recycle Bin, so Windows would delete it for good.";
            return null;
        }

        // OneDrive's own folders, by the names it leaves in the environment
        public static Func<string[]> OneDriveForTest;
        static bool InOneDrive(string path) =>
            (OneDriveForTest != null ? OneDriveForTest() : new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable)).Any(d => !string.IsNullOrEmpty(d) && Paths.Under(path, d));

        // every place OneDrive really syncs on this PC, shared libraries too: from its own settings as well as those names
        internal static List<string> OneDriveDirs()
        {
            if (OneDriveForTest != null) return OneDriveForTest().ToList();
            var all = new List<string> { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable).ToList();
            void Each(string key, Action<Microsoft.Win32.RegistryKey> look)
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                        foreach (var n in k?.GetSubKeyNames() ?? new string[0]) using (var s = k.OpenSubKey(n)) if (s != null) look(s);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            const string accounts = @"Software\Microsoft\OneDrive\Accounts";
            Each(accounts, k =>
            {
                all.Add(k.GetValue("UserFolder") as string);
                Each(accounts + "\\" + Path.GetFileName(k.Name) + @"\Tenants", t => all.AddRange(t.GetValueNames()));
            });
            Each(@"Software\SyncEngines\Providers\OneDrive", k => all.Add(k.GetValue("MountPoint") as string));
            return all.Where(d => !string.IsNullOrEmpty(d) && d.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // why it gets the stronger question, or null. Refill's own sorted files aren't important just because the files
        // folder sits on the Desktop or in Documents; the Documents type inside it is
        public static string Important(Settings st, IList<string> protectedDirs, string path)
        {
            string name = Path.GetFileName(path.TrimEnd('\\', '/'));
            bool dir = Directory.Exists(path);
            foreach (var n in st.NeverTouch)
                if (n.IndexOf('\\') >= 0 ? Paths.Under(path, n) : Classifier.Wildcard(n).IsMatch(name)) return "On your never-touch list";
            string pour = Engine.PourFolder();
            foreach (var p in protectedDirs ?? new List<string>())
                if (Paths.Under(path, p) && !Paths.Same(p, pour)) return "In a folder Refill never touches";
            var linked = st.Linked.Where(f => Paths.Under(path, f.Path)).OrderByDescending(f => f.Path.Length).FirstOrDefault();
            if (linked != null) return "In your linked folder " + linked.Label;
            if (In(path, st.UniFolder) || dir && st.UniFolder.Length > 0 && Paths.Under(st.UniFolder, path)) return "In your class folder";
            string docs = string.IsNullOrEmpty(st.FilesRoot) ? "" : st.TargetDir(Kind.Documents);
            if (In(path, docs)) return "In your sorted Documents";
            if (In(path, st.FilesRoot)) return null;
            if (In(path, Folder(Environment.SpecialFolder.MyDocuments))) return "In Documents";
            if (In(path, Folder(Environment.SpecialFolder.DesktopDirectory))) return "On your Desktop";
            return null;
        }

        // reads the disk (folder sizes can take a moment): call it off the window's thread
        public static DeletePlan Plan(FileOps ops, Settings st, IList<string> protectedDirs, IEnumerable<string> paths, Func<string, string> also = null)   // also: another reason for the stronger question
        {
            var plan = new DeletePlan();
            var room = new BinRoom();
            foreach (var path in paths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string no = Refusal(ops, path);
                if (no != null) { plan.Stay.Add((path, no)); continue; }
                if (!room.Fits(path)) { plan.Stay.Add((path, "The Recycle Bin has no room left for it, so Windows would delete something for good.")); continue; }
                plan.Go.Add(path);
                if (InOneDrive(path)) plan.Online++;
                string why = string.Join(". ", new[] { Important(st, protectedDirs, path), also?.Invoke(path) }.Where(x => x != null));
                if (why.Length == 0) why = null;
                if (Directory.Exists(path))
                {
                    var inside = FileOps.Tree(path).Take(100000).ToList();
                    plan.Folders++; plan.Inside += inside.Count;
                    var names = st.NeverTouch.Where(n => n.IndexOf('\\') < 0).Select(Classifier.Wildcard).ToList();
                    if (why == null && inside.Any(f => names.Any(w => w.IsMatch(Path.GetFileName(f))))) why = "Holds files on your never-touch list";
                }
                if (why != null) plan.Important.Add((path, why));
            }
            return plan;
        }

        public static Func<string, long> RoomForTest;

        // the line about OneDrive, or null
        public static string OnlineWords(DeletePlan plan) => plan.Online == 0 ? null
            : plan.Online == 1 && plan.Go.Count == 1 ? "It is in OneDrive, so the online copy goes too." : (plan.Online == plan.Go.Count ? "They are" : plan.Online + (plan.Online == 1 ? " is" : " are")) + " in OneDrive, so the online " + (plan.Online == 1 ? "copy goes" : "copies go") + " too.";

        public static string Title(DeletePlan plan)
        {
            if (plan.Go.Count == 1) return "Delete " + Short(Path.GetFileName(plan.Go[0].TrimEnd('\\', '/'))) + "?";
            return "Delete " + plan.Go.Count + (plan.Folders == 0 ? " files?" : " items?");
        }
        static string Short(string name) => name.Length > 34 ? name.Substring(0, 31) + "…" : name;

        public static string Words(DeletePlan plan)
        {
            var lines = new List<string>();
            if (plan.Go.Count > 1) { lines.AddRange(plan.Go.Take(6).Select(p => Path.GetFileName(p.TrimEnd('\\', '/')))); if (plan.Go.Count > 6) lines.Add("and " + (plan.Go.Count - 6) + " more"); lines.Add(""); }
            if (plan.Folders > 0) lines.Add((plan.Go.Count == 1 ? "A folder with " : "Folders with ") + plan.Inside.ToString("N0") + (plan.Inside == 1 ? " file inside." : " files inside."));
            lines.Add((plan.Go.Count == 1 ? "It goes" : "They go") + " to the Recycle Bin. Undo brings " + (plan.Go.Count == 1 ? "it" : "them") + " back.");
            if (OnlineWords(plan) != null) lines.Add(OnlineWords(plan));
            if (plan.Stay.Count > 0) { lines.Add(""); lines.Add("These stay:"); lines.Add(plan.StayLines()); }
            return string.Join("\n", lines);
        }

        // the question; true only for a clear yes
        public static bool Ask(IWin32Window over, DeletePlan plan, float s)
        {
            if (AnswerForTest != null) return AnswerForTest(plan);
            using (var d = plan.Important.Count > 0 ? (DarkDialog)new ImportantDelete(plan, s) : new DarkConfirm(Title(plan), Words(plan), "Delete", s))
                return d.ShowDialog(over) == DialogResult.OK;
        }

        // the whole thing. `run` does a job off the window's thread and hands the result back on it (the main window shows
        // Pause and Cancel for big ones); `say` shows a line; `done` gets the result, or null when nothing was touched.
        // atOnce: a test's window, which checks on its own thread and can't answer a box
        public static void Start(Control over, FileOps ops, Settings st, IList<string> protectedDirs, IEnumerable<string> paths, float s,
                                 Action<string> say, Action<OpResult> done, Action<Func<OpResult>, Action<OpResult>> run = null, bool atOnce = false, Func<string, string> also = null)
        {
            var list = paths.ToList();
            if (list.Count == 0) return;
            run = run ?? ((job, then) => Later(over, job, then));
            Action<DeletePlan> ask = plan =>
            {
                if (plan.Go.Count == 0)
                {
                    if (plan.Stay.Count > 0) say(plan.Stay.Count == 1 ? plan.Stay[0].why : "Nothing was deleted.\n" + plan.StayLines());
                    done(null);
                    return;
                }
                if (!(atOnce && AnswerForTest == null) && !Ask(over.FindForm(), plan, s)) { done(null); return; }
                run(() => ops.Recycle(plan.Go, null, true), done);
            };
            if (atOnce || AnswerForTest != null) { ask(Plan(ops, st, protectedDirs, list, also)); return; }
            DeletePlan made = null;
            Later(over, () => { made = Plan(ops, st, protectedDirs, list, also); return new OpResult(); }, r =>
            {
                if (made == null) { say(r.Errors.FirstOrDefault() ?? "Couldn't check those files."); done(null); }
                else ask(made);
            });
        }

        // off the window's thread, and back onto it
        static void Later(Control over, Func<OpResult> job, Action<OpResult> then)
        {
            Task.Run(() =>
            {
                OpResult r;
                try { r = job(); } catch (Exception ex) { Log.Crash(ex); r = new OpResult { Errors = { ex.Message } }; }
                try { if (!over.IsDisposed && over.IsHandleCreated) over.BeginInvoke((Action)(() => { try { then(r); } catch (Exception ex) { Log.Crash(ex); } })); }
                catch (Exception hid) { Log.Hidden(hid); }
            });
        }
    }

    // the stronger question: every important file with its whole path and why, Cancel already chosen
    class ImportantDelete : DarkDialog
    {
        readonly FlatBtn no;

        public ImportantDelete(DeletePlan plan, float s) : base(plan.Important.Count == 1 ? "Delete an important file?" : "Delete important files?", s, 200)
        {
            using (var f = Theme.Body(10f))
            {
                var lines = new List<string>();
                if (plan.Go.Count > plan.Important.Count) { lines.Add(plan.Go.Count + " to delete, " + plan.Important.Count + " of them important:"); lines.Add(""); }
                foreach (var (path, why) in plan.Important.Take(6)) { lines.Add(why + ":"); lines.AddRange(Wrap(path, f, S(412))); lines.Add(""); }
                if (plan.Important.Count > 6) { lines.Add("and " + (plan.Important.Count - 6) + " more important ones"); lines.Add(""); }
                if (plan.Folders > 0) lines.Add("Folders with " + plan.Inside.ToString("N0") + " files inside go too.");
                lines.Add((plan.Go.Count == 1 ? "It goes" : "They go") + " to the Recycle Bin. Undo brings " + (plan.Go.Count == 1 ? "it" : "them") + " back.");
                if (DeleteFiles.OnlineWords(plan) != null) lines.AddRange(Wrap(DeleteFiles.OnlineWords(plan), f, S(412)));
                if (plan.Stay.Count > 0) { lines.Add("These stay:"); lines.AddRange(plan.StayLines().Split('\n').SelectMany(l => Wrap(l, f, S(412)))); }
                string text = string.Join("\n", lines);
                int high = Math.Min(S(420), TextRenderer.MeasureText(text, f).Height + S(8));
                Controls.Add(new SLabel { Text = text, Font = Theme.Body(10f), ForeColor = Theme.Sub, Location = new Point(S(24), S(58)), Size = new Size(S(412), high), BackColor = Theme.Bg, UseMnemonic = false });
                int y = S(58) + high + S(14);
                ClientSize = new Size(ClientSize.Width, y + S(52));
                var yes = new FlatBtn("Delete anyway", s) { Location = new Point(S(24), y), Width = S(140), ForeColor = Theme.Red };
                yes.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
                no = new FlatBtn("Cancel", s, true) { Location = new Point(S(460 - 24 - 130), y), Width = S(130) };
                no.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
                Controls.Add(no);
                Controls.Add(yes);
            }
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); no.Focus(); }   // Enter alone never deletes these

        // a path with no spaces still has to fit: it breaks after a backslash
        public static List<string> Wrap(string text, Font f, int width)
        {
            var lines = new List<string>();
            var line = "";
            foreach (var part in System.Text.RegularExpressions.Regex.Split(text, @"(?<=[\\/ ])"))
            {
                if (line.Length > 0 && Ux.Wide(line + part, f, TextFormatFlags.Default) > width) { lines.Add(line); line = ""; }
                line += part;
                while (line.Length > 8 && Ux.Wide(line, f, TextFormatFlags.Default) > width)
                {
                    int n = line.Length - 1;
                    while (n > 8 && Ux.Wide(line.Substring(0, n), f, TextFormatFlags.Default) > width) n--;
                    lines.Add(line.Substring(0, n)); line = line.Substring(n);
                }
            }
            if (line.Length > 0) lines.Add(line);
            return lines;
        }
    }
}
