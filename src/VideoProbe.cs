using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Refill
{
    // Video thumbnails for the Gallery: Windows' own thumbnail (the same one Explorer shows), through
    // IShellItemImageFactory. Call from an STA thread (the Gallery's loader thread is one).
    static class VideoProbe
    {
        const int SIIGBF_RESIZETOFIT = 0x0, SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr h);

        // longest side about max; null when Windows has no thumbnail for it (then the Gallery shows a video glyph)
        public static Bitmap Thumb(string path, int max, bool readyOnly = false)
        {
            IShellItemImageFactory f = null; IntPtr hbm = IntPtr.Zero;
            try
            {
                var iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out f) < 0 || f == null) return null;
                // THUMBNAILONLY: a real frame or nothing (never the generic file icon)
                if (f.GetImage(new NativeSize { cx = max, cy = max }, SIIGBF_RESIZETOFIT | SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY | (readyOnly ? 0x10 : 0), out hbm) < 0 || hbm == IntPtr.Zero) return null;
                Bitmap bmp;
                using (var raw = Image.FromHbitmap(hbm)) bmp = new Bitmap(raw);   // a copy that doesn't depend on the HBITMAP
                if (Math.Max(bmp.Width, bmp.Height) > max * 3 / 2)
                {
                    double k = (double)max / Math.Max(bmp.Width, bmp.Height);
                    var small = new Bitmap(bmp, Math.Max(1, (int)(bmp.Width * k)), Math.Max(1, (int)(bmp.Height * k)));
                    bmp.Dispose(); bmp = small;
                }
                return bmp;
            }
            catch { return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (f != null) try { Marshal.ReleaseComObject(f); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeSize { public int cx, cy; }

    // ShObjIdl_core.h
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }
}
