using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // Clipboard, drag and the file work behind them, in one place so every page does it the same way.
    // Data safety: nothing is ever overwritten, moves are written in History (Undo puts them back), deleting is only ever the
    // Recycle Bin, and a linked folder stays look only unless its "Let Refill organise this" switch says otherwise.
    static class FileActions
    {
        // ------------------------------------------------------------ what may change
        // The organise switch lives with the linked folder. Until it is wired up every linked folder is look only:
        //   FileActions.Organise = f => f.Organise;
        public static Func<LinkedFolder, bool> Organise = _ => false;

        public const string LookOnly = "That folder is linked, so Refill only looks at it. Turn on \"Let Refill organise this\" for it to change things.";

        // may new files be put into this folder?
        public static bool CanAdd(Settings st, IEnumerable<string> never, string dir, out string why)
        {
            why = null;
            if (string.IsNullOrEmpty(dir)) { why = "There's no folder to put it in."; return false; }
            foreach (var p in never ?? Enumerable.Empty<string>()) if (Paths.Under(dir, p)) { why = "Refill never touches that folder."; return false; }
            foreach (var f in st.Linked) if (Paths.Under(dir, f.Path) && !Organise(f)) { why = LookOnly; return false; }
            return true;
        }

        // may this file or folder be moved, renamed or deleted?
        public static bool CanChange(Settings st, IEnumerable<string> never, string path, out string why)
        {
            why = null;
            if (string.IsNullOrEmpty(path)) { why = "There's nothing there."; return false; }
            foreach (var p in never ?? Enumerable.Empty<string>()) if (Paths.Under(path, p) || Paths.Under(p, path)) { why = "Refill never touches that folder."; return false; }
            // inside a linked folder, or a folder that holds one
            foreach (var f in st.Linked) if ((Paths.Under(path, f.Path) || Paths.Under(f.Path, path)) && !Organise(f)) { why = LookOnly; return false; }
            // the root of a linked folder itself stays where it is, switch or no switch: moving it would break the link
            foreach (var f in st.Linked) if (Paths.Same(path, f.Path)) { why = "That's a linked folder itself. Unlink it first, or move it in Explorer."; return false; }
            return true;
        }

        // ------------------------------------------------------------ clipboard
        const string DropEffectName = "Preferred DropEffect";

        // files for the clipboard or a drag, the way Explorer packs them (cut keeps its meaning: whoever pastes, moves)
        public static DataObject Data(IList<string> files, bool cut)
        {
            var list = new StringCollection();
            list.AddRange(files.ToArray());
            var data = new DataObject();
            data.SetFileDropList(list);
            data.SetData(DropEffectName, false, new MemoryStream(BitConverter.GetBytes((int)(cut ? DragDropEffects.Move : DragDropEffects.Copy | DragDropEffects.Link))));
            return data;
        }

        public static bool ToClipboard(IList<string> files, bool cut)
        {
            if (files == null || files.Count == 0) return false;
            try
            {
                var data = Data(files, cut);
                // one picture also goes on as a picture, so Paint and chat apps paste it straight in
                if (!cut && files.Count == 1 && GalleryItem.IsPicture(files[0]) && File.Exists(files[0])) AddPicture(data, files[0]);
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }

        static void AddPicture(DataObject data, string path)
        {
            try
            {
                if (new FileInfo(path).Length > 30L << 20) return;   // a huge picture: the file alone
                Bitmap bmp = null;
                try { using (var fs = File.OpenRead(path)) using (var img = Image.FromStream(fs)) bmp = new Bitmap(img); }
                catch { bmp = ImageProbe.Thumb(path, 4096); }   // webp and friends: Windows' own decoder
                if (bmp == null) return;
                data.SetImage(bmp);
                var png = new MemoryStream();
                bmp.Save(png, ImageFormat.Png);
                data.SetData("PNG", false, png);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static List<string> FilesOn(IDataObject d)
        {
            try { if (d != null && d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f) return f.ToList(); }
            catch (Exception hid) { Log.Hidden(hid); }
            return new List<string>();
        }

        // was it cut (so pasting moves)?
        public static bool IsCut(IDataObject d)
        {
            try
            {
                if (d != null && d.GetDataPresent(DropEffectName) && d.GetData(DropEffectName) is MemoryStream m)
                {
                    var b = m.ToArray();
                    if (b.Length < 4) return false;
                    var e = (DragDropEffects)BitConverter.ToInt32(b, 0);
                    return (e & DragDropEffects.Move) != 0 && (e & DragDropEffects.Copy) == 0;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        // ------------------------------------------------------------ drag
        // a drag that started in Refill: the window must not treat it as new files to sort
        public static List<string> Dragging { get; private set; }

        // copies by default (as before); Shift moves, only when allowMove says these files may move
        public static void DragOut(Control from, IList<string> files, bool allowMove)
        {
            var there = files.Where(Paths.Exists).ToList();
            if (there.Count == 0) return;
            Dragging = there;
            try { from.DoDragDrop(Data(there, false), DragDropEffects.Copy | DragDropEffects.Link | (allowMove ? DragDropEffects.Move : 0)); }
            catch (Exception ex) { Log.Crash(ex); }
            finally { Dragging = null; }
        }

        // Explorer's rule for a drop on a folder: Ctrl copies, Shift moves, else move on the same drive and copy across drives
        public static DragDropEffects EffectFor(IList<string> files, DragDropEffects allowed, int keyState, string targetDir, bool preferCopy = false)
        {
            if (files == null || files.Count == 0 || string.IsNullOrEmpty(targetDir)) return DragDropEffects.None;
            // into itself or a folder inside itself: no
            foreach (var f in files) if (Directory.Exists(f) && Paths.Under(targetDir, f)) return DragDropEffects.None;
            bool ctrl = (keyState & 8) != 0, shift = (keyState & 4) != 0;
            bool move = shift || !ctrl && !preferCopy && files.All(f => SameDrive(f, targetDir));
            if (move && files.All(f => Paths.Same(Path.GetDirectoryName(f) ?? "", targetDir))) return DragDropEffects.None;   // already there
            var want = move ? DragDropEffects.Move : DragDropEffects.Copy;
            return (allowed & want) != 0 ? want : (allowed & DragDropEffects.Copy);
        }

        static bool SameDrive(string a, string b)
        {
            try { return string.Equals(Path.GetPathRoot(Paths.Full(a)), Path.GetPathRoot(Paths.Full(b)), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // ------------------------------------------------------------ copy and move
        public sealed class Done
        {
            public int Count, Skipped;
            public readonly List<string> Errors = new List<string>(), Made = new List<string>();
            public readonly List<(string from, string to)> Moves = new List<(string, string)>();
        }

        // names that are already taken in dir (the caller asks before Put: keep both is the default, or skip them)
        public static List<string> Clashes(IEnumerable<string> files, string dir) =>
            files.Where(f => !Paths.Same(Path.GetDirectoryName(f) ?? "", dir) && Paths.Exists(Path.Combine(dir, Path.GetFileName(f.TrimEnd('\\', '/'))))).Select(f => Path.GetFileName(f.TrimEnd('\\', '/'))).ToList();

        // copies or moves files and folders into dir. A taken name gets "name (2)"; nothing is ever written over.
        public static Done Put(Engine engine, IList<string> files, string dir, bool move, bool skipTaken = false)
        {
            var res = new Done();
            var step = new Step();
            string batch = "files-" + History.NewId();
            foreach (var given in files)
            {
                string src = given.TrimEnd('\\', '/'), name = Path.GetFileName(src);
                try
                {
                    bool isDir = Directory.Exists(src);
                    if (!isDir && !File.Exists(src)) { res.Errors.Add(name + ": it isn't there anymore."); continue; }
                    if (isDir && Paths.Under(dir, src)) { res.Errors.Add(name + ": a folder can't go inside itself."); continue; }
                    bool here = Paths.Same(Path.GetDirectoryName(src) ?? "", dir);
                    if (here && move) { res.Skipped++; continue; }
                    if (skipTaken && !here && Paths.Exists(Path.Combine(dir, name))) { res.Skipped++; continue; }
                    string dst = Mover.FreeName(dir, name, isDir);
                    if (move)
                    {
                        long size = 0; if (!isDir) size = new FileInfo(src).Length;
                        var rec = engine.Hist.Plan(batch, isDir ? Kind.Folders : Classifier.ByExtension(src) ?? Kind.Other, Paths.Full(src), dst, size, "you moved it here", Zone.Site(src));
                        try { Mover.MoveExact(src, dst); }
                        catch (Exception ex) { engine.Hist.Failed(rec.Id, ex.Message); throw; }
                        engine.Hist.Done(rec.Id);
                        DlKeep.Rekey(src, dst); DlSortTo.Rekey(src, dst);
                        step.Moved.Add((rec.Id, src, dst));
                        res.Moves.Add((src, dst));
                    }
                    else
                    {
                        if (isDir) CopyFolder(src, dst); else File.Copy(src, dst, false);
                        step.Made.Add(Stamp(dst));
                    }
                    res.Made.Add(dst); res.Count++;
                }
                catch (Exception ex) { Log.Write("files: " + given + ": " + ex.Message); res.Errors.Add(name + ": " + Plain(ex)); }
            }
            Remember(step);
            return res;
        }

        static string Plain(Exception ex) =>
            ex is UnauthorizedAccessException ? "Windows wouldn't allow it." : ex.Message;

        // a whole folder, copied under a temporary name first so a half copy never looks finished. Links aren't followed.
        static void CopyFolder(string src, string dst)
        {
            string tmp = dst + Mover.PartialSuffix;
            if (Paths.Exists(tmp)) throw new IOException("Already exists: " + tmp);
            try
            {
                var todo = new Stack<(string from, string to)>();
                todo.Push((src, tmp));
                while (todo.Count > 0)
                {
                    var (from, to) = todo.Pop();
                    Directory.CreateDirectory(to);
                    foreach (var f in new DirectoryInfo(from).EnumerateFiles()) File.Copy(f.FullName, Path.Combine(to, f.Name), false);
                    foreach (var d in new DirectoryInfo(from).EnumerateDirectories())
                        if ((d.Attributes & FileAttributes.ReparsePoint) == 0) todo.Push((d.FullName, Path.Combine(to, d.Name)));
                }
                Directory.Move(tmp, dst);
            }
            catch
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); }   // only our own half copy
                throw;
            }
        }

        // ------------------------------------------------------------ paste a picture or text as a file
        public static string SavePicture(Image img, string dir)
        {
            Directory.CreateDirectory(dir);
            string f = Mover.FreeName(dir, "Pasted picture " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".png");
            img.Save(f, ImageFormat.Png);
            Made(new[] { f });
            return f;
        }

        public static string SaveText(string text, string dir)
        {
            Directory.CreateDirectory(dir);
            string f = Mover.FreeName(dir, "Pasted text " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".txt");
            File.WriteAllText(f, text, new UTF8Encoding(false));
            Made(new[] { f });
            return f;
        }

        // ------------------------------------------------------------ Recycle Bin
        public static Done Recycle(IList<string> files)
        {
            var res = new Done();
            foreach (var f in files)
            {
                if (!Paths.Exists(f)) continue;
                if (Native.Recycle(f)) res.Count++;
                else res.Errors.Add(Path.GetFileName(f) + ": " + (Native.LastRecycleWhy ?? "it's open or in use."));
            }
            return res;
        }

        // ------------------------------------------------------------ Ctrl+Z
        sealed class Step
        {
            public readonly List<(string id, string from, string to)> Moved = new List<(string, string, string)>();
            public readonly List<(string path, long size, DateTime at)> Made = new List<(string, long, DateTime)>();
        }
        static readonly List<Step> steps = new List<Step>();
        public static bool CanUndo { get { lock (steps) return steps.Count > 0; } }
        public static void Forget() { lock (steps) steps.Clear(); }

        static void Remember(Step s)
        {
            if (s.Moved.Count == 0 && s.Made.Count == 0) return;
            lock (steps) { steps.Add(s); if (steps.Count > 30) steps.RemoveAt(0); }
        }

        static (string, long, DateTime) Stamp(string path) =>
            File.Exists(path) ? (path, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path)) : (path, -1L, DateTime.MinValue);

        // files made elsewhere (a converted file, a PDF from photos): Ctrl+Z sends them to the Recycle Bin
        public static void Made(IEnumerable<string> paths)
        {
            var s = new Step();
            foreach (var p in paths) if (Paths.Exists(p)) s.Made.Add(Stamp(p));
            Remember(s);
        }

        // a rename (or any move) already written in History
        public static void Moved(MoveRecord r)
        {
            if (r == null) return;
            var s = new Step(); s.Moved.Add((r.Id, r.From, r.To)); Remember(s);
        }

        // puts the newest step back. Returns what couldn't be undone, in plain words (empty = all of it went back).
        public static Done Undo(Engine engine)
        {
            Step s;
            lock (steps) { if (steps.Count == 0) return new Done(); s = steps[steps.Count - 1]; steps.RemoveAt(steps.Count - 1); }
            var res = new Done();
            for (int i = s.Moved.Count - 1; i >= 0; i--)
            {
                string e = engine.Undo(s.Moved[i].id);
                if (e == null) res.Count++; else res.Errors.Add(Path.GetFileName(s.Moved[i].to) + ": " + e);
            }
            foreach (var (path, size, at) in s.Made)
            {
                if (!Paths.Exists(path)) continue;
                if (size >= 0 && File.Exists(path) && (new FileInfo(path).Length != size || File.GetLastWriteTimeUtc(path) != at))
                { res.Errors.Add(Path.GetFileName(path) + " was changed since, so it stays."); continue; }
                if (Native.Recycle(path)) res.Count++;
                else res.Errors.Add(Path.GetFileName(path) + ": " + (Native.LastRecycleWhy ?? "it's open or in use."));
            }
            return res;
        }
    }
}
