using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // What search results and the Shelf can do with files. Copy, cut and drag are the same ones every page uses
    // (FileActions), and what may be changed is decided where the file work is (FileOps), so the "Let Refill organise this"
    // switch counts here too.
    static class FindActions
    {
        public static Func<IList<string>, string> Copy = paths => Put(paths, false);
        public static Func<IList<string>, string> Cut = paths => Put(paths, true);
        public static Func<Control, IList<string>, bool, DragDropEffects> Drag = FileActions.DragOut;
        public static Func<string, bool> MayChange = path =>
        {
            try { return Rules().MayChange(path, out _); }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        };

        // only asked what may be touched: needs the settings, never the history
        static FileOps Rules() => new FileOps(new Engine(Settings.Load(), null, null));

        // the line to say when MayChange said no
        public static string WhyNot(string path)
        {
            try { if (!Rules().MayChange(path, out string why) && why != null) return why; }
            catch (Exception hid) { Log.Hidden(hid); }
            return "Linked folders are look only. Use Copy.";
        }

        static string Put(IList<string> paths, bool cut)
        {
            var there = paths.Where(Paths.Exists).ToArray();
            if (there.Length == 0) return "That isn't there anymore.";
            if (cut)
                foreach (var p in there) if (!MayChange(p)) return WhyNot(p);
            return FileActions.ToClipboard(there, cut) ? null : "Another app is holding the clipboard. Try again.";
        }

        // a move he asked for: a free name (never over another file), each file in History, and Undo by the result's batch
        public static OpResult Move(History hist, IList<string> paths, string dir)
        {
            var may = paths.Where(MayChange).ToList();
            var r = FileByHand.Ops(hist, out _, out _).Move(may, dir);
            foreach (var p in paths.Except(may)) r.Errors.Add(Paths.Exists(p) ? WhyNot(p) : "That isn't there anymore.");
            if (r.Paths.Count == 0 && r.Errors.Count == 0) r.Errors.Add("It's already in that folder.");
            return r;
        }

        // copies into a folder, keeping both when a name is taken
        public static OpResult CopyTo(History hist, IList<string> paths, string dir) => FileByHand.Ops(hist, out _, out _).Copy(paths, dir);

        public static void Open(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        public static void Reveal(string path)
        {
            try { System.Diagnostics.Process.Start(EnginePacks.SystemTool("explorer.exe"), "/select,\"" + path + "\"")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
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
