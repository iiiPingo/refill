using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // Which screen the popups and the New download window open on (Settings > General > Popups > Screen), in the screen's
    // own pixels and at its own scale. The hidden watcher is scaled for one screen only, so these two windows are made and
    // moved inside Real(), where Windows hands out real pixels.
    static class Screens
    {
        public sealed class Info
        {
            public string Name = "";           // \\.\DISPLAY2
            public Rectangle Bounds, Work;
            public int Dpi = 96;
            public bool Primary;
            public int Number => int.TryParse(new string(Name.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray()), out int n) ? n : 0;   // as Windows numbers them
        }

        public static Func<List<Info>> ListForTest;
        public static Func<string> FrontForTest;    // the screen of the window in front, else the mouse's

        static bool Windows => Environment.OSVersion.Platform == PlatformID.Win32NT;
        static bool? aware;
        // the app is; the tests' process is not, and takes what Windows makes up for it
        static bool Aware => aware ?? (aware = Windows && IsProcessDPIAware()).Value;

        public static int SystemDpi { get { if (!Aware) return 96; try { return (int)GetDpiForSystem(); } catch (EntryPointNotFoundException) { return 96; } } }

        // this thread works in real pixels until the scope is left
        public struct Scope : IDisposable
        {
            internal IntPtr Was;
            public void Dispose() { if (Was != IntPtr.Zero) try { SetThreadDpiAwarenessContext(Was); } catch (Exception hid) { Log.Hidden(hid); } }
        }
        public static Scope Real()
        {
            var s = new Scope();
            if (Aware) try { s.Was = SetThreadDpiAwarenessContext(Native.PerMonitorV2); } catch (EntryPointNotFoundException) { }
            return s;
        }

        // in the pixels that window was made in (the glass of a popup, drawn from the frame clock)
        public static Scope As(IntPtr window)
        {
            var s = new Scope();
            if (Aware && window != IntPtr.Zero) try { s.Was = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window)); } catch (EntryPointNotFoundException) { }
            return s;
        }

        public static List<Info> All()
        {
            if (ListForTest != null) return ListForTest();
            if (!Aware) return Screen.AllScreens.Select(x => new Info { Name = x.DeviceName, Bounds = x.Bounds, Work = x.WorkingArea, Primary = x.Primary }).ToList();
            var list = new List<Info>();
            using (Real())
            {
                EnumProc each = (IntPtr m, IntPtr dc, IntPtr r, IntPtr d) =>
                {
                    var mi = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                    if (!GetMonitorInfo(m, ref mi)) return true;
                    var i = new Info { Name = mi.Device ?? "", Bounds = mi.Monitor.ToRectangle(), Work = mi.Work.ToRectangle(), Primary = (mi.Flags & 1) != 0, Dpi = SystemDpi };
                    try { if (GetDpiForMonitor(m, 0, out uint x, out _) == 0 && x > 0) i.Dpi = (int)x; }
                    catch (DllNotFoundException) { }
                    list.Add(i);
                    return true;
                };
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, each, IntPtr.Zero);
                GC.KeepAlive(each);
            }
            return list;
        }

        // the one he picked while it is plugged in; else (and on Auto) the front window's, else the mouse's
        public static Info Pick(string chosen)
        {
            var all = All();
            if (all.Count == 0) return new Info { Bounds = Screen.PrimaryScreen.Bounds, Work = Screen.PrimaryScreen.WorkingArea, Primary = true };
            var mine = string.IsNullOrEmpty(chosen) ? null : all.FirstOrDefault(x => Same(x.Name, chosen));
            if (mine != null) return mine;
            string front = FrontForTest != null ? FrontForTest() : Front();
            return all.FirstOrDefault(x => Same(x.Name, front)) ?? all.FirstOrDefault(x => x.Primary) ?? all[0];
        }
        // the same screen as it is now (the taskbar moved, the resolution changed); unplugged, Auto again
        public static Info Now(Info was, string chosen) => was == null ? Pick(chosen) : All().FirstOrDefault(x => Same(x.Name, was.Name)) ?? Pick(chosen);
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // A taskbar that hides itself is not taken off the working area, so a window in that corner lies over its clock
        // when it comes back: its height is kept free
        public static Rectangle Usable(Rectangle work)
        {
            if (ListForTest != null) return work;
            try
            {
                var on = All().FirstOrDefault(x => x.Work == work);
                if (on == null) return work;
                var all = on.Bounds;
                for (int edge = 0; edge < 4; edge++)
                {
                    var d = new AppBar { Edge = edge, Rc = new Native.Rect { Left = all.Left, Top = all.Top, Right = all.Right, Bottom = all.Bottom } };
                    d.Size = System.Runtime.InteropServices.Marshal.SizeOf(d);
                    var bar = SHAppBarMessage(0xB, ref d);   // ABM_GETAUTOHIDEBAREX
                    if (bar == IntPtr.Zero || !GetWindowRect(bar, out var r)) continue;
                    int left = work.Left, top = work.Top, right = work.Right, bottom = work.Bottom;
                    if (edge == 0) left = Math.Max(left, all.Left + r.Right - r.Left);
                    else if (edge == 1) top = Math.Max(top, all.Top + r.Bottom - r.Top);
                    else if (edge == 2) right = Math.Min(right, all.Right - (r.Right - r.Left));
                    else bottom = Math.Min(bottom, all.Bottom - (r.Bottom - r.Top));
                    if (right - left > 200 && bottom - top > 200) work = Rectangle.FromLTRB(left, top, right, bottom);
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return work;
        }
        [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(int msg, ref AppBar data);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.Rect r);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct AppBar { public int Size; public IntPtr Hwnd; public int Callback, Edge; public Native.Rect Rc; public IntPtr Param; }

        static string Front()
        {
            if (!Windows) return "";
            try
            {
                using (Real())
                {
                    IntPtr w = GetForegroundWindow(), m = IntPtr.Zero;
                    if (w != IntPtr.Zero && !Desktop(w)) m = MonitorFromWindow(w, 2);
                    if (m == IntPtr.Zero) { GetCursorPos(out var p); m = MonitorFromPoint(p, 2); }
                    var mi = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                    return GetMonitorInfo(m, ref mi) ? mi.Device : "";
                }
            }
            catch (Exception hid) { Log.Hidden(hid); return ""; }
        }
        // the desktop or the taskbar in front means no window is: the mouse says where he is
        static bool Desktop(IntPtr w)
        {
            var name = new System.Text.StringBuilder(64);
            GetClassName(w, name, name.Capacity);
            string n = name.ToString();
            return n == "Progman" || n == "WorkerW" || n == "Shell_TrayWnd" || n == "Shell_SecondaryTrayWnd";
        }

        // a window's place in real pixels, whichever way it was made (Form.Bounds is in its own kind)
        public static Rectangle WindowRect(Form f)
        {
            if (Aware) using (Real()) if (GetWindowRect(f.Handle, out var r)) return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            return f.Bounds;
        }

        public static Point Mouse { get { using (Real()) { return Windows && GetCursorPos(out var p) ? new Point(p.X, p.Y) : Cursor.Position; } } }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MonitorInfo { public int Size; public RECT Monitor, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
        delegate bool EnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, EnumProc proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsProcessDPIAware();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr w, int flags);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PT p, int flags);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out PT p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    }
}
