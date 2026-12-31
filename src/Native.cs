using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Refill
{
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr hWnd);
        // per-monitor DPI (Windows 10 1703 and later; older Windows: these throw and the window stays system DPI aware)
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        public static readonly IntPtr PerMonitorV2 = (IntPtr)(-4);   // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        public const int WM_DPICHANGED = 0x02E0;
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        // the DPI of the screen a window is on (0 when Windows can't say)
        public static int WindowDpi(IntPtr hwnd) { try { return (int)GetDpiForWindow(hwnd); } catch { return 0; } }
        // windows made on this thread from now on follow each screen's own scale (crisp on every screen) instead of being
        // stretched by Windows; false when this Windows can't
        public static bool PerMonitorThread() { try { return SetThreadDpiAwarenessContext(PerMonitorV2) != IntPtr.Zero; } catch { return false; } }

        [DllImport("shell32.dll")] public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
        [DllImport("shell32.dll")] public static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        // Windows may refuse a new window the focus and flash its taskbar button instead, which holds a hidden taskbar open over it
        [StructLayout(LayoutKind.Sequential)] struct FlashInfo { public int Size; public IntPtr Window; public int Flags, Count, Time; }
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo f);
        public static void NoFlash(IntPtr h) { try { var f = new FlashInfo { Size = Marshal.SizeOf(typeof(FlashInfo)), Window = h }; FlashWindowEx(ref f); } catch (Exception hid) { Log.Hidden(hid); } }
        [StructLayout(LayoutKind.Sequential)] public struct WTA_OPTIONS { public uint Flags, Mask; }
        [DllImport("uxtheme.dll")] public static extern int SetWindowThemeAttribute(IntPtr h, int attr, ref WTA_OPTIONS o, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        // Refill's window and its hidden half close. An archive job that is still working finishes first, unless `atOnce`:
        // Minibar's Stop ends whatever is left after a few seconds, and stopping cleanly is better than that
        public static void CloseRefill(bool atOnce = false) => PostMessage(HWND_BROADCAST, WM_EXIT, atOnce ? IntPtr.Zero : LetFinish, IntPtr.Zero);
        public static readonly IntPtr LetFinish = (IntPtr)1;
        // the clipboard catcher: Windows tells the watcher when the clipboard changes (WM_CLIPBOARDUPDATE), no polling
        public const int WM_CLIPBOARDUPDATE = 0x031D;
        // the PC is awake again after sleep (WM_POWERBROADCAST with either "resumed")
        public static bool WokeUp(System.Windows.Forms.Message m) => m.Msg == 0x0218 && ((long)m.WParam == 0x12 || (long)m.WParam == 0x7);
        [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        // HWND_TOPMOST / HWND_NOTOPMOST without moving, sizing or activating; WinForms' TopMost can be lost when an owner or dialog changes the z-order
        public static void KeepOnTop(IntPtr h, bool on) { try { SetWindowPos(h, on ? (IntPtr)(-1) : (IntPtr)(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); } catch (Exception hid) { Log.Hidden(hid); } }
        // puts a window just below another one in the z-order (a topmost window placed there stops being topmost), without moving or activating it
        public static void PutBelow(IntPtr h, IntPtr above) { try { if (above != IntPtr.Zero && above != h) SetWindowPos(h, above, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); } catch (Exception hid) { Log.Hidden(hid); } }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        // the window he's using now (IntPtr.Zero where user32 isn't there)
        public static IntPtr Foreground() { try { return GetForegroundWindow(); } catch { return IntPtr.Zero; } }
        // h is the window itself, or a dialog or popup it owns (a folder picker, a message box)
        public static bool OwnedBy(IntPtr h, IntPtr owner)
        {
            try
            {
                for (int i = 0; i < 16 && h != IntPtr.Zero; i++) { if (h == owner) return true; h = GetWindow(h, 4); }   // GW_OWNER
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }
        // a mouse button is down, or was pressed since the last look
        public static bool MousePressed()
        {
            try { int any = (ushort)GetAsyncKeyState(0x01) | (ushort)GetAsyncKeyState(0x02) | (ushort)GetAsyncKeyState(0x04); return (any & 0x8001) != 0; }   // VK_LBUTTON, VK_RBUTTON, VK_MBUTTON
            catch { return false; }
        }
        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xffff;
        // window messages shared by the window, the watcher and "Refill.exe --exit" (registered names never change)
        // a message id shared with other Refill windows; 0 (never matches) where user32 isn't there, so nothing else in here breaks
        // the tests use names of their own: a test that says "exit" must never reach the Refill that is really running
        internal static readonly string Mine = AppDomain.CurrentDomain.FriendlyName.StartsWith("RefillTests", StringComparison.OrdinalIgnoreCase) ? "Test." : "";
        static int Msg(string name) { try { return RegisterWindowMessage(Mine + name); } catch { return 0; } }
        public static readonly int WM_SHOW = Msg("Refill.Show.v1");
        public static readonly int WM_GALLERY = Msg("Refill.Gallery.v1");   // the latest files strip's "All files"
        public static readonly int WM_EXIT = Msg("Refill.Exit.v1");
        public static readonly int WM_OPEN = Msg("Refill.Open.v1");     // a magnet or .torrent was opened with Refill
        public static readonly int WM_CHANGED = Msg("Refill.Changed.v1");   // settings or history changed
        static readonly IntPtr Me = new IntPtr(System.Diagnostics.Process.GetCurrentProcess().Id);
        // tells every Refill process; it carries who said it, so the watcher needn't start over for its own news
        public static void TellChanged()
        {
            try { PostMessage(HWND_BROADCAST, WM_CHANGED, Me, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }
        }
        public static bool FromHere(IntPtr who) => who == Me;
        public static readonly int WM_MBTHEME = Msg("Minibar.Theme.v1");   // Minibar's "Apply to all apps" wrote theme= and accent= in settings.ini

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
            catch (Exception hid) { Log.Hidden(hid); }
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

        public static bool WriteStream(string file, string stream, byte[] data, bool flush = false)
        {
            using (var h = CreateFile(file + ":" + stream, GENERIC_WRITE, 0, IntPtr.Zero, CREATE_ALWAYS, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                using (var fs = new FileStream(h, FileAccess.Write)) { fs.Write(data, 0, data.Length); if (flush) fs.Flush(true); }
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

        // a drive with a Recycle Bin (a fixed local drive). On USB sticks and network drives Windows deletes for good instead
        public static bool CanRecycle(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).DriveType == DriveType.Fixed; }
            catch { return false; }
        }

        // why the last Recycle said no when it wasn't Windows refusing (the file is too big for the Recycle Bin), else null
        public static string LastRecycleWhy;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder name, int size);

        // would Windows keep this file in the Recycle Bin? A file bigger than the bin's size (Recycle Bin > Properties), or a
        // drive set to "Don't move files to the Recycle Bin", is deleted for good instead, so Undo couldn't bring it back.
        public const string UnreadWhy = "Part of it can't be read, so Refill can't tell whether the Recycle Bin would keep it.";
        public static bool FitsRecycleBin(string path) => FitsRecycleBin(path, out _);
        public static bool FitsRecycleBin(string path, out bool unread)
        {
            unread = false;
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return true;
            try
            {
                long size;
                if (File.Exists(path)) size = new FileInfo(path).Length;
                else if (Directory.Exists(path)) { size = FileOps.WholeSize(path); if (size < 0) { unread = true; return false; } }
                else return true;   // gone already: nothing can be lost
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                var vol = new System.Text.StringBuilder(64);
                if (string.IsNullOrEmpty(root) || !GetVolumeNameForVolumeMountPoint(root.EndsWith("\\") ? root : root + "\\", vol, vol.Capacity)) return true;
                string guid = vol.ToString();
                int a = guid.IndexOf('{'), b = guid.IndexOf('}');
                if (a < 0 || b < a) return true;
                return FitsBin(size, RecycleSetting(guid.Substring(a, b - a + 1), "MaxCapacity"), RecycleSetting(guid.Substring(a, b - a + 1), "NukeOnDelete"));
            }
            catch { return true; }   // can't tell: Windows' own choice, as before
        }

        // the rule on its own (MaxCapacity is in MB; no value read means the drive's default, which is never small)
        public static bool FitsBin(long size, int? maxMB, int? nuke)
        {
            if (nuke == 1) return false;
            if (maxMB == null || maxMB <= 0) return true;
            return size <= (long)maxMB.Value * 1024 * 1024;
        }

        // the most the drive's Recycle Bin keeps, in bytes (long.MaxValue when it isn't said; 0 when it keeps nothing)
        public static long RecycleBinRoom(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return long.MaxValue;
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                var vol = new System.Text.StringBuilder(64);
                if (string.IsNullOrEmpty(root) || !GetVolumeNameForVolumeMountPoint(root.EndsWith("\\") ? root : root + "\\", vol, vol.Capacity)) return long.MaxValue;
                string guid = vol.ToString();
                int a = guid.IndexOf('{'), b = guid.IndexOf('}');
                if (a < 0 || b < a) return long.MaxValue;
                guid = guid.Substring(a, b - a + 1);
                if (RecycleSetting(guid, "NukeOnDelete") == 1) return 0;
                return RecycleSetting(guid, "MaxCapacity") is int mb && mb > 0 ? (long)mb * 1024 * 1024 : long.MaxValue;
            }
            catch { return long.MaxValue; }
        }

        static int? RecycleSetting(string guid, string name)
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + guid))
                return k?.GetValue(name) is int v ? v : (int?)null;
        }

        public static bool Recycle(string path)
        {
            LastRecycleWhy = null;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT && !CanRecycle(path)) { LastRecycleWhy = "This drive has no Recycle Bin (a USB stick or a network drive), so Windows would delete it for good. Refill left it where it is."; return false; }
            if (!FitsRecycleBin(path, out bool unread)) { LastRecycleWhy = (unread ? UnreadWhy : "It's too big for the Recycle Bin, so Windows would delete it for good.") + " Refill left it where it is."; return false; }
            const uint FO_DELETE = 3;
            const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;   // the last one: ask, never delete for good in silence
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = Path.GetFullPath(path) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !Paths.Exists(path);
        }

        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        // a game or video is full screen (or a presentation is on): Windows' own "busy" answer, as Focus assist uses
        // busy false: only a real full screen game or a presentation. "Busy" also comes for a plain maximized window when the taskbar hides itself
        public static bool SomethingFullScreen() => SomethingFullScreen(!IsZoomed(FrontNow()));
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] static extern IntPtr FrontNow();
        public static bool SomethingFullScreen(bool busy)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
            try
            {
                if (SHQueryUserNotificationState(out int q) != 0) return false;
                return Holds(q, busy);   // QUNS_BUSY, QUNS_RUNNING_D3D_FULL_SCREEN, QUNS_PRESENTATION_MODE
            }
            catch { return false; }
        }

        internal static bool Holds(int state, bool busy) => state == 2 && busy || state == 3 || state == 4;

        // free space on the drive a folder is on, in bytes (-1 when it can't be read)
        public static long FreeBytes(string folder)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(folder));
                if (string.IsNullOrEmpty(root)) return -1;
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch { return -1; }
        }

        // puts a file back from the Recycle Bin (Undo after "Extract and clean"), through the Shell's own Restore.
        // Windows only; false when it isn't there anymore or the Shell won't.
        // is this Recycle Bin entry the file we put there? Same ending (from its own name or its $R... file), same size when known
        public static bool SameBinned(string wanted, string shownName, string binnedPath, long size, long binnedSize)
        {
            string ext = Path.GetExtension(wanted);
            string have = Path.HasExtension(shownName ?? "") && string.Equals(shownName, wanted, StringComparison.OrdinalIgnoreCase) ? Path.GetExtension(shownName)
                        : !string.IsNullOrEmpty(binnedPath) ? Path.GetExtension(binnedPath) : null;
            if (have == null) return string.Equals(shownName, wanted, StringComparison.OrdinalIgnoreCase);   // can't see an ending: only an exact name
            if (!string.Equals(have, ext, StringComparison.OrdinalIgnoreCase)) return false;
            return size <= 0 || binnedSize <= 0 || size == binnedSize;
        }

        static long BinSize(object it)
        {
            try
            {
                object v = it.GetType().InvokeMember("ExtendedProperty", System.Reflection.BindingFlags.InvokeMethod, null, it, new object[] { "System.Size" });
                return v == null ? -1 : Convert.ToInt64(v);
            }
            catch { return -1; }
        }

        public static bool Unrecycle(string path, long size = -1)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || string.IsNullOrEmpty(path) || Paths.Exists(path)) return false;
            object shell = null;
            try
            {
                var t = Type.GetTypeFromProgID("Shell.Application");
                if (t == null) return false;
                shell = Activator.CreateInstance(t);
                object bin = t.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { 10 });   // the Recycle Bin
                if (bin == null) return false;
                object items = bin.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, bin, null);
                int n = (int)items.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, items, null);
                string dir = Path.GetDirectoryName(Path.GetFullPath(path)), name = Path.GetFileName(path);
                object best = null; DateTime bestWhen = DateTime.MinValue;
                for (int i = 0; i < n; i++)
                {
                    object it = items.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, items, new object[] { i });
                    if (it == null) continue;
                    string nm = it.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, it, null) as string;
                    string from = it.GetType().InvokeMember("ExtendedProperty", System.Reflection.BindingFlags.InvokeMethod, null, it, new object[] { "System.Recycle.DeletedFrom" }) as string;
                    if (from == null || !string.Equals(Path.GetFullPath(from).TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(nm, name, StringComparison.OrdinalIgnoreCase) && !string.Equals(nm, Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase)) continue;
                    // Explorer can hide endings, so "photos" may be photos.zip or photos.rar: the binned file's own ending
                    // (its $R... name keeps it) and, when known, its size must match too
                    string binned = null;
                    try { binned = it.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, it, null) as string; } catch (Exception hid) { Log.Hidden(hid); }
                    if (!SameBinned(name, nm, binned, size, BinSize(it))) continue;
                    object when = it.GetType().InvokeMember("ExtendedProperty", System.Reflection.BindingFlags.InvokeMethod, null, it, new object[] { "System.Recycle.DateDeleted" });
                    DateTime w = when is DateTime d ? d : DateTime.MinValue;
                    if (best == null || w > bestWhen) { best = it; bestWhen = w; }
                }
                if (best == null) return false;
                best.GetType().InvokeMember("InvokeVerb", System.Reflection.BindingFlags.InvokeMethod, null, best, new object[] { "undelete" });
                for (int i = 0; i < 40 && !Paths.Exists(path); i++) System.Threading.Thread.Sleep(50);
                return Paths.Exists(path);   // a file or a folder
            }
            catch (Exception ex) { Log.Write("restore from the Recycle Bin: " + ex.Message); return false; }
            finally { if (shell != null) try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); } catch (Exception hid) { Log.Hidden(hid); } }
        }
    }
}
