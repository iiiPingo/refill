using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // The window's own title bar: back and forward at the left, the three window buttons at the right, and the rest drags it.
    // Windows keeps the frame (shadow, edges, snapping, the system menu) and is told which part is which, so its snap menu
    // opens on the maximize button and a double click, a right click and a drag do what they do everywhere.
    partial class MainWindow
    {
        const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_NCMOUSEMOVE = 0xA0, WM_NCLBUTTONDOWN = 0xA1, WM_NCLBUTTONUP = 0xA2, WM_NCLBUTTONDBLCLK = 0xA3, WM_NCRBUTTONDOWN = 0xA4, WM_NCRBUTTONUP = 0xA5, WM_NCMOUSELEAVE = 0x2A2, WM_WINDOWPOSCHANGED = 0x47;
        const int HTCLIENT = 1, HTCAPTION = 2, HTMIN = 8, HTMAX = 9, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTCLOSE = 20;
        const int BackArrow = 1, ForwardArrow = 2;

        int CapH => S(38);   // the strip across the top: the side menu and the page both start under it
        bool Covered => look != null || player != null || NoMenu;   // something fills the window under the title bar, the side menu too
        public bool NoMenu;   // Setup has the window to itself (MainWindow.Setup.cs)
        Rectangle CapRow => new Rectangle(0, 0, ClientSize.Width, CapH);
        // what the pages, quick look and the player have to themselves
        Rectangle Body => new Rectangle(0, CapH, ClientSize.Width, Math.Max(0, ClientSize.Height - CapH));

        // the arrows stand in the window's corner, over the side menu, on every page and with the menu folded; the window buttons as far from theirs
        Rectangle CapBtn(int id)
        {
            int d = S(28), y = S(5), step = S(32), left = S(6);
            switch (id)
            {
                case BackArrow: return new Rectangle(left, y, d, d);
                case ForwardArrow: return new Rectangle(left + step, y, d, d);
                case HTCLOSE: return new Rectangle(ClientSize.Width - S(6) - d, y, d, d);
                case HTMAX: return new Rectangle(ClientSize.Width - S(6) - d - step, y, d, d);
                default: return new Rectangle(ClientSize.Width - S(6) - d - (NoMenu ? 1 : 2) * step, y, d, d);
            }
        }
        // Setup has no pages to go back to, and no need to fill the screen (a double click on the strip still does)
        bool CapHas(int id) => !NoMenu || id == HTCLOSE || id == HTMIN;
        public Rectangle CapButtonForTest(int id) => CapBtn(id);
        public int CapHoverForTest => capOver;
        public int CapForTest => CapH;

        // the arrow or window button at a point. They reach the window's edge, so the corner of a big window still closes it
        int CapAt(Point p)
        {
            if (p.Y < 0 || p.Y >= CapH) return 0;
            int gap = S(2);
            foreach (int id in new[] { HTCLOSE, HTMAX, HTMIN, BackArrow, ForwardArrow })
            {
                if (!CapHas(id)) continue;
                var r = CapBtn(id);
                if (p.X >= r.X - gap && (p.X < r.Right + gap || id == HTCLOSE)) return id;
            }
            return 0;
        }

        bool CanBrowse(int dir) => SetUp && (look != null || player != null ? dir < 0 : dir < 0 ? trailAt > 0 : trailAt < trail.Count - 1);
        public bool CanBrowseForTest(int dir) => CanBrowse(dir);
        string CapTip(int id) => id == BackArrow ? "Back (Alt+Left)" : id == ForwardArrow ? "Forward (Alt+Right)" : "";

        int capOver, capDown;
        void CapDirty() { if (IsHandleCreated && !IsDisposed) Invalidate(CapRow); }
        void CapHover(int id)
        {
            if (id == capOver) return;
            capOver = id; if (id == 0 || id != capDown) capDown = 0;
            CapDirty();
        }

        void DrawCap(Graphics g)
        {
            bool big = WindowState == FormWindowState.Maximized;
            void One(int id, string glyph, bool enabled, float size)
            {
                if (CapHas(id)) RoundButton.Draw(g, CapBtn(id), glyph, s, 900 + id, capOver == id, capDown == id, false, enabled, true, size, id == HTCLOSE ? Theme.Red : (Color?)null);
            }
            One(BackArrow, "\uE72B", CanBrowse(-1), 17);
            One(ForwardArrow, "\uE72A", CanBrowse(1), 17);
            One(HTMIN, "\uE921", true, 15);
            One(HTMAX, big ? "\uE923" : "\uE739", true, 15);
            One(HTCLOSE, "\uE711", true, 15);
            // another window is in use: the title bar steps back a little
            if (asleep && !GlassUi.On) using (var b = new SolidBrush(Kit.Alpha(Theme.Bg, .45))) g.FillRectangle(b, 0, 0, ClientSize.Width, CapH);
        }

        bool asleep;
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); asleep = true; CapDirty(); }

        // ------------------------------------------------------------ the frame
        [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.Rect r);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TrackMouse t);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(int msg, ref AppBar data);
        [StructLayout(LayoutKind.Sequential)] struct TrackMouse { public int Size, Flags; public IntPtr Hwnd; public int Hover; }
        [StructLayout(LayoutKind.Sequential)] struct AppBar { public int Size; public IntPtr Hwnd; public int Callback, Edge; public Native.Rect Rc; public IntPtr Param; }

        static int Metric(int index, int windowDpi) { try { return GetSystemMetricsForDpi(index, (uint)windowDpi); } catch (EntryPointNotFoundException) { return GetSystemMetrics(index); } }
        // the invisible edge Windows keeps round a window to take hold of (its size on this window's screen)
        Size Frame()
        {
            int d = IsHandleCreated ? Native.WindowDpi(Handle) : 0;
            if (d <= 0) d = 96;
            int pad = Metric(92, d);
            return new Size(Metric(32, d) + pad, Metric(33, d) + pad);
        }

        protected override Size SizeFromClientSize(Size client)
        {
            var f = Frame();
            return new Size(client.Width + 2 * f.Width, client.Height + f.Height);   // no title bar of Windows' own on top
        }

        // back from maximized or minimized WinForms sets the old size again with a title bar's height added, and the window
        // would grow each time. Windows has already put it back as it was.
        bool posChanged;
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (posChanged && WindowState == FormWindowState.Normal && (specified & BoundsSpecified.Size) != 0 && GetWindowRect(Handle, out var now))
            { width = now.Right - now.Left; height = now.Bottom - now.Top; }
            base.SetBoundsCore(x, y, width, height, specified);
        }

        // a taskbar that hides itself comes back only when a big window leaves it a sliver of its edge
        static void LeaveTaskbar(ref Native.Rect r, Rectangle screen)
        {
            for (int edge = 0; edge < 4; edge++)
            {
                var d = new AppBar { Edge = edge, Rc = new Native.Rect { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom } };
                d.Size = Marshal.SizeOf(d);
                if (SHAppBarMessage(0xB, ref d) == IntPtr.Zero) continue;   // ABM_GETAUTOHIDEBAREX
                if (edge == 0) r.Left += 2; else if (edge == 1) r.Top += 2; else if (edge == 2) r.Right -= 2; else r.Bottom -= 2;
            }
        }

        // Windows' own window menu, where the title bar was right-clicked
        void SystemMenu(IntPtr at)
        {
            var menu = GetSystemMenu(Handle, false);
            if (menu == IntPtr.Zero) return;
            bool big = WindowState == FormWindowState.Maximized;
            void Can(int item, bool on) => EnableMenuItem(menu, item, on ? 0 : 1);
            Can(0xF120, big); Can(0xF010, !big); Can(0xF000, !big); Can(0xF020, true); Can(0xF030, !big);   // restore, move, size, minimize, maximize
            SetMenuDefaultItem(menu, 0xF060, 0);
            long l = at.ToInt64();
            int did = TrackPopupMenu(menu, 0x100, unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff)), 0, Handle, IntPtr.Zero);   // TPM_RETURNCMD
            if (did != 0) PostMessage(Handle, 0x112, (IntPtr)did, at);   // WM_SYSCOMMAND
        }
        [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr h, bool revert);
        [DllImport("user32.dll")] static extern int EnableMenuItem(IntPtr menu, int item, int flags);
        [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, int item, int byPosition);
        [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr h, IntPtr rect);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        // true: the message is dealt with
        bool CapMessage(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_NCCALCSIZE:
                {
                    if (m.LParam == IntPtr.Zero) return false;
                    var before = (Native.Rect)Marshal.PtrToStructure(m.LParam, typeof(Native.Rect));
                    base.WndProc(ref m);   // Windows' edges on every side, then the title bar's room goes to the window
                    var after = (Native.Rect)Marshal.PtrToStructure(m.LParam, typeof(Native.Rect));
                    bool big = IsZoomed(m.HWnd);
                    after.Top = before.Top + (big ? Frame().Height : 0);   // a big window hangs over the screen by its edge
                    if (big) LeaveTaskbar(ref after, Screen.FromRectangle(Rectangle.FromLTRB(before.Left, before.Top, before.Right, before.Bottom)).Bounds);
                    Marshal.StructureToPtr(after, m.LParam, false);
                    m.Result = IntPtr.Zero;
                    return true;
                }
                case 0x317: m.LParam = (IntPtr)(m.LParam.ToInt64() & ~2L); return false;   // WM_PRINT: without Windows' old title bar over this one
                case WM_WINDOWPOSCHANGED:
                {
                    bool was = posChanged; posChanged = true;
                    try { base.WndProc(ref m); } finally { posChanged = was; }
                    return true;
                }
                case WM_NCHITTEST:
                {
                    base.WndProc(ref m);
                    if ((int)m.Result != HTCLIENT) return true;
                    long l = m.LParam.ToInt64();
                    var p = PointToClient(new Point(unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff))));
                    int edge = (int)Math.Round(6 * dpi * mon), corner = edge * 2;
                    if (!IsZoomed(Handle) && p.Y < edge) m.Result = (IntPtr)(p.X < corner ? HTTOPLEFT : p.X >= ClientSize.Width - corner ? HTTOPRIGHT : HTTOP);
                    else if (p.Y < CapH) { int at = CapAt(p); m.Result = (IntPtr)(at >= HTMIN ? at : at > 0 ? HTCLIENT : HTCAPTION); }
                    return true;
                }
                case WM_NCMOUSEMOVE:
                {
                    int at = (int)m.WParam;
                    CapHover(at == HTMIN || at == HTMAX || at == HTCLOSE ? at : 0);
                    var t = new TrackMouse { Flags = 0x12, Hwnd = Handle };   // TME_LEAVE | TME_NONCLIENT
                    t.Size = Marshal.SizeOf(t);
                    TrackMouseEvent(ref t);
                    return false;
                }
                case WM_NCMOUSELEAVE: if (capOver >= HTMIN) CapHover(0); return false;
                case WM_NCRBUTTONDOWN: case WM_NCRBUTTONUP:
                    if (m.Msg == WM_NCRBUTTONUP && (int)m.WParam != 0) SystemMenu(m.LParam);
                    return true;
                case WM_NCLBUTTONDOWN: case WM_NCLBUTTONDBLCLK:
                {
                    int at = (int)m.WParam;
                    if (at != HTMIN && at != HTMAX && at != HTCLOSE) return false;
                    capOver = capDown = at; CapDirty();
                    return true;   // or Windows draws its own old buttons over these
                }
                case WM_NCLBUTTONUP:
                {
                    int at = (int)m.WParam, down = capDown;
                    capDown = 0; CapDirty();
                    if (at != HTMIN && at != HTMAX && at != HTCLOSE) return false;
                    if (at != down) return true;
                    if (at == HTCLOSE) BeginInvoke((Action)Close);
                    else { capOver = 0; WindowState = at == HTMIN ? FormWindowState.Minimized : WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; }
                    return true;
                }
            }
            return false;
        }
    }
}