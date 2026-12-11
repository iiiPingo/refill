using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Refill
{
    static class Native
    {
        [DllImport("shell32.dll")] public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
        [DllImport("shell32.dll")] public static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] public struct WTA_OPTIONS { public uint Flags, Mask; }
        [DllImport("uxtheme.dll")] public static extern int SetWindowThemeAttribute(IntPtr h, int attr, ref WTA_OPTIONS o, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        // HWND_TOPMOST / HWND_NOTOPMOST without moving, sizing or activating; WinForms' TopMost can be lost when an owner or dialog changes the z-order
        public static void KeepOnTop(IntPtr h, bool on) { try { SetWindowPos(h, on ? (IntPtr)(-1) : (IntPtr)(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); } catch { } }
        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xffff;
        // window messages shared by the window, the watcher and "Refill.exe --exit" (registered names never change)
        // a message id shared with other Refill windows; 0 (never matches) where user32 isn't there, so nothing else in here breaks
        static int Msg(string name) { try { return RegisterWindowMessage(name); } catch { return 0; } }
        public static readonly int WM_SHOW = Msg("Refill.Show.v1");
        public static readonly int WM_EXIT = Msg("Refill.Exit.v1");
        public static readonly int WM_OPEN = Msg("Refill.Open.v1");     // a magnet or .torrent was opened with Refill
        public static readonly int WM_CHANGED = Msg("Refill.Changed.v1");   // settings or history changed

        public const uint MOVEFILE_WRITE_THROUGH = 0x8;
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool MoveFileEx(string from, string to, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool GetVolumePathName(string path, StringBuilder volume, int len);

        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
        public const uint OPEN_EXISTING = 3, CREATE_ALWAYS = 2;
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        // the volume a path lives on ("C:\", or a mount point), so moves within one volume stay a rename
        public static string VolumeOf(string path)
        {
            try
            {
                var sb = new StringBuilder(1024);
                if (GetVolumePathName(Path.GetFullPath(path), sb, sb.Capacity)) return sb.ToString().TrimEnd('\\').ToUpperInvariant();
            }
            catch { }
            return (Path.GetPathRoot(Path.GetFullPath(path)) ?? "").TrimEnd('\\').ToUpperInvariant();
        }

        // ---- alternate data streams (the "downloaded from the internet" mark lives in path:Zone.Identifier)
        public static byte[] ReadStream(string file, string stream)
        {
            using (var h = CreateFile(file + ":" + stream, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                using (var fs = new FileStream(h, FileAccess.Read))
                using (var ms = new MemoryStream())
                {
                    fs.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        public static bool WriteStream(string file, string stream, byte[] data)
        {
            using (var h = CreateFile(file + ":" + stream, GENERIC_WRITE, 0, IntPtr.Zero, CREATE_ALWAYS, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                using (var fs = new FileStream(h, FileAccess.Write)) fs.Write(data, 0, data.Length);
                return true;
            }
        }

        // ---- Recycle Bin (never a hard delete)
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        public static bool Recycle(string path)
        {
            const uint FO_DELETE = 3;
            const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = Path.GetFullPath(path) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
        }
    }
}
