using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // What search results and the Shelf can do with files. Copy, Cut and Drag are delegates on purpose: when the shared
    // clipboard and drag file (FileActions, part B) is merged, they are pointed at it and nothing else here changes.
    static class FindActions
    {
        public static Func<IList<string>, string> Copy = paths => Put(paths, false);
        public static Func<IList<string>, string> Cut = paths => Put(paths, true);
        public static Func<Control, IList<string>, bool, DragDropEffects> Drag = (from, paths, move) =>
        {
            var there = paths.Where(Paths.Exists).ToArray();
            if (there.Length == 0) return DragDropEffects.None;
            return from.DoDragDrop(new DataObject(DataFormats.FileDrop, there), move ? DragDropEffects.Move | DragDropEffects.Copy : DragDropEffects.Copy);
        };
        // part D's "Let Refill organise this" switch plugs in here: until then a linked folder is look only
        public static Func<string, bool> MayChange = path =>
        {
            try { return LinkedFolders.Owner(path, Settings.Load().Linked) == null; }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        };

        static string Put(IList<string> paths, bool cut)
        {
            var there = paths.Where(Paths.Exists).ToArray();
            if (there.Length == 0) return "That isn't there anymore.";
            if (cut && !there.All(MayChange)) return "Linked folders are look only. Use Copy.";
            try
            {
                var list = new StringCollection();
                list.AddRange(there);
                var data = new DataObject();
                data.SetFileDropList(list);
                // what Explorer reads to tell Cut (2) from Copy (5)
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
                Clipboard.SetDataObject(data, true);
                return null;
            }
            catch (Exception ex) { Log.Hidden(ex); return "Another app is holding the clipboard. Try again."; }
        }

        // a move he asked for: a free name (never over another file), written to History so Undo puts it back
        public static MoveRecord Move(History hist, string path, string dir, out string error)
        {
            error = null;
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) { error = "That isn't there anymore."; return null; }
            if (!MayChange(path)) { error = "Linked folders are look only. Use Copy."; return null; }
            if (Paths.Same(Path.GetDirectoryName(path), dir)) { error = "It's already in that folder."; return null; }
            if (isDir && Paths.Under(dir, path)) { error = "A folder can't go inside itself."; return null; }
            long size = 0;
            try { if (!isDir) size = new FileInfo(path).Length; } catch (Exception hid) { Log.Hidden(hid); }
            string to = Mover.FreeName(dir, Path.GetFileName(path.TrimEnd('\\', '/')), isDir);
            var kind = isDir ? Kind.Folders : Classifier.ByExtension(path) ?? Kind.Other;
            var rec = hist.Plan("", kind, Paths.Full(path), to, size, "you moved it", "");
            try
            {
                DlKeep.Add(to);   // put somewhere by hand: the sorter leaves it there
                Mover.MoveExact(path, to);
                hist.Done(rec.Id);
                return hist.Get(rec.Id);
            }
            catch (Exception ex)
            {
                hist.Failed(rec.Id, ex.Message);
                error = ex is IOException || ex is UnauthorizedAccessException ? "Windows wouldn't move it. It may be open in another app." : ex.Message;
                return null;
            }
        }

        // copies into a folder, keeping both when a name is taken
        public static string CopyTo(IList<string> paths, string dir)
        {
            string error = null;
            foreach (var p in paths)
            {
                try
                {
                    bool isDir = Directory.Exists(p);
                    if (!isDir && !File.Exists(p)) continue;
                    if (isDir && Paths.Under(dir, p)) { error = "A folder can't go inside itself."; continue; }
                    string to = Mover.FreeName(dir, Path.GetFileName(p.TrimEnd('\\', '/')), isDir);
                    if (isDir) CopyDir(new DirectoryInfo(p), to); else File.Copy(p, to, false);
                }
                catch (Exception ex) { Log.Hidden(ex); error = "Couldn't copy " + Path.GetFileName(p) + ": " + ex.Message; }
            }
            return error;
        }

        static void CopyDir(DirectoryInfo from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in from.GetFiles()) f.CopyTo(Path.Combine(to, f.Name), false);
            foreach (var d in from.GetDirectories())
                if ((d.Attributes & FileAttributes.ReparsePoint) == 0) CopyDir(d, Path.Combine(to, d.Name));   // never follow a junction
        }

        public static void Open(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        public static void Reveal(string path)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }
    }

    // Windows' own icon for a kind of file or a folder, for results that have no preview picture
    static class FileIcons
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        static readonly Dictionary<string, Bitmap> made = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        public static Bitmap Get(string ext, bool folder)
        {
            string key = folder ? "<folder>" : ext ?? "";
            if (made.TryGetValue(key, out var b)) return b;
            b = null;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                try
                {
                    var info = new SHFILEINFO();
                    // by the ending alone (USEFILEATTRIBUTES): the file itself is never opened
                    SHGetFileInfo(folder ? "folder" : "file" + key, folder ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf(info), 0x100 | 0x10);
                    if (info.hIcon != IntPtr.Zero)
                    {
                        try { using (var i = Icon.FromHandle(info.hIcon)) b = i.ToBitmap(); }
                        finally { DestroyIcon(info.hIcon); }
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            if (made.Count < 300) made[key] = b;
            return b;
        }
    }
}
