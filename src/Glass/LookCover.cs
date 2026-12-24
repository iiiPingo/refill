using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // Changing the whole look (glass on or off, Dark and OLED, the text size, osu! mode, a theme from Minibar) builds every
    // page again. That happens behind a picture of the window as it was; once the new look is on screen the picture fades out.
    // It is a window of its own that the mouse goes through, and it never stays longer than a second.
    sealed class LookCover : NativeWindow, IDisposable
    {
        const int FadeMs = 180, GiveUpMs = 800, LastMs = 1000;
        static LookCover current;
        public static bool Showing => current != null;

        readonly Form form;
        IntPtr shot;          // the picture, once: a fade only changes how much of it shows
        readonly SZ size;
        readonly Tween fade;
        readonly Timer look = new Timer { Interval = 15 };
        readonly System.Diagnostics.Stopwatch since = new System.Diagnostics.Stopwatch();
        Func<bool> ready;
        bool fading, gone;

        // does the change, with the window as it was on top until the new look is there
        public static void Behind(Form f, Action change)
        {
            var c = Over(f);
            try { change(); }
            finally { c?.Lift(); }
        }

        static LookCover Over(Form f)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !f.IsHandleCreated || !f.Visible || f.WindowState == FormWindowState.Minimized || !Native.IsWindowVisible(f.Handle)) return null;
            LookCover c = null;
            try { c = new LookCover(f); }
            catch (Exception ex) { Log.Crash(ex); c?.Dispose(); return null; }
            current?.Dispose();   // the new picture is up already
            current = c;
            return c;
        }

        LookCover(Form f)
        {
            form = f;
            GetWindowRect(f.Handle, out var all);
            if (DwmGetWindowAttribute(f.Handle, 9, out var seen, Marshal.SizeOf(typeof(RECT))) != 0) seen = all;   // without the invisible border
            int w = seen.R - seen.L, h = seen.B - seen.T;
            if (w <= 0 || h <= 0) throw new InvalidOperationException("no window to cover");
            using (var b = Picture(f, all, seen, w, h)) shot = b.GetHbitmap(Color.FromArgb(0));
            size = new SZ { W = w, H = h };
            fade = new Tween(1, () => Put((byte)Math.Round(255 * Ease.Clamp01(fade.Value))));
            fade.Done += Dispose;
            look.Tick += (o, e) => { try { Look(); } catch (Exception ex) { Log.Crash(ex); Dispose(); } };
            try
            {
                CreateHandle(new CreateParams
                {
                    Caption = "", Parent = f.Handle, X = seen.L, Y = seen.T, Width = w, Height = h,
                    Style = unchecked((int)0x80000000),                              // WS_POPUP
                    ExStyle = 0x80000 | 0x20 | 0x80 | 0x08000000                      // layered, clicks go through, no taskbar button, never active
                });
                if (!Put(255)) throw new InvalidOperationException("the cover has no picture");
                ShowWindow(Handle, 8);   // SW_SHOWNA
            }
            catch { DeleteObject(shot); shot = IntPtr.Zero; look.Dispose(); if (Handle != IntPtr.Zero) DestroyHandle(); throw; }
            f.Move += Off; f.VisibleChanged += Off; f.FormClosed += Off;
        }

        // as it is on screen, glass and title bar too; its corners cut as Windows rounds them
        static Bitmap Picture(Form f, RECT all, RECT seen, int w, int h)
        {
            using (var raw = new Bitmap(all.R - all.L, all.B - all.T, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(raw))
                {
                    var dc = g.GetHdc();
                    bool ok;
                    try { ok = PrintWindow(f.Handle, dc, 2); }   // PW_RENDERFULLCONTENT
                    finally { g.ReleaseHdc(dc); }
                    if (!ok) throw new InvalidOperationException("no picture of the window");
                }
                var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b))
                using (var br = new TextureBrush(raw, WrapMode.Clamp))
                {
                    br.TranslateTransform(all.L - seen.L, all.T - seen.T);
                    bool round = f.WindowState != FormWindowState.Maximized && Environment.OSVersion.Version.Build >= 22000;
                    if (!round) { g.FillRectangle(br, 0, 0, w, h); return b; }
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var p = Theme.Round(new Rectangle(0, 0, w, h), 8 * f.DeviceDpi / 96f)) g.FillPath(br, p);
                }
                return b;
            }
        }

        // the change is made: gone once the window has painted (and its glass has a picture made after the change)
        void Lift()
        {
            if (gone) return;
            var host = GlassUi.On ? GlassUi.Of(form) : null;
            long was = host?.FrameNo ?? 0;
            ready = () => host == null || !host.Alive || host.Covers && host.FrameNo > was;
            host?.Wake();
            since.Restart();
            look.Start();
        }

        void Look()
        {
            long ms = since.ElapsedMilliseconds;
            if (ms >= LastMs || form.IsDisposed) { Dispose(); return; }
            if (fading || ms < GiveUpMs && !ready()) return;
            fading = true;
            if (Anim.Enabled) fade.To(0, FadeMs); else Dispose();
        }

        void Off(object o, EventArgs e) { if (since.IsRunning) Dispose(); }   // the window moved off from under it

        public void Dispose()
        {
            if (gone) return;
            gone = true;
            if (current == this) current = null;
            look.Stop(); look.Dispose();
            form.Move -= Off; form.VisibleChanged -= Off; form.FormClosed -= Off;
            if (Handle != IntPtr.Zero) DestroyHandle();
            DeleteObject(shot); shot = IntPtr.Zero;
        }

        bool Put(byte alpha)
        {
            if (gone || Handle == IntPtr.Zero) return false;
            IntPtr mem = CreateCompatibleDC(IntPtr.Zero), old = SelectObject(mem, shot);
            try
            {
                var full = size; var from = new PT();
                var bl = new BLEND { Alpha = alpha, Format = 1 };
                return UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, ref full, mem, ref from, 0, ref bl, 2);   // ULW_ALPHA
            }
            finally { SelectObject(mem, old); DeleteDC(mem); }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out RECT r, int size);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    }
}
