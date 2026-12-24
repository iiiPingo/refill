using System;
using System.Runtime.InteropServices;

namespace Refill
{
    // What Refill needs to know about an image: its size and whether it really uses transparency.
    // Read with WIC (Windows Imaging Component), which also reads webp/heic/avif when Windows has those codecs;
    // System.Drawing can't. Only one frame is decoded, scaled down to at most 256 px first, so huge images stay cheap.
    class ImageInfo
    {
        public int Width, Height;
        public bool Transparent;
    }

    static class ImageProbe
    {
        static readonly Guid CLSID_WICImagingFactory = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
        static Guid Bgra32 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90f");   // GUID_WICPixelFormat32bppBGRA

        public static Func<string, ImageInfo> Override;   // the Linux render harness only (Mono has no WIC)

        public static ImageInfo Read(string path)
        {
            if (Override != null) return Override(path);
            IWICImagingFactory f = null; IWICBitmapDecoder dec = null; IWICBitmapFrameDecode frame = null;
            IWICBitmapScaler scaler = null; IWICFormatConverter conv = null;
            try
            {
                f = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_WICImagingFactory));
                // GENERIC_READ, WICDecodeMetadataCacheOnDemand
                dec = f.CreateDecoderFromFilename(path, IntPtr.Zero, 0x80000000, 0);
                frame = dec.GetFrame(0);
                frame.GetSize(out uint w, out uint h);
                var info = new ImageInfo { Width = (int)w, Height = (int)h };
                if (w == 0 || h == 0) return info;

                // scan the alpha of a small copy (a 30000x30000 image would otherwise be 3.6 GB)
                double k = Math.Min(1.0, 256.0 / Math.Max(w, h));
                uint sw = Math.Max(1, (uint)Math.Round(w * k)), sh = Math.Max(1, (uint)Math.Round(h * k));
                conv = f.CreateFormatConverter();
                IWICBitmapSource src = frame;
                if (sw != w || sh != h)
                {
                    scaler = f.CreateBitmapScaler();
                    scaler.Initialize(frame, sw, sh, 3);   // Fant
                    src = scaler;
                }
                conv.Initialize(src, ref Bgra32, 0, IntPtr.Zero, 0, 0);
                uint stride = sw * 4;
                var px = new byte[stride * sh];
                conv.CopyPixels(IntPtr.Zero, stride, (uint)px.Length, px);
                info.Transparent = HasRealTransparency(px);
                return info;
            }
            catch { return null; }
            finally
            {
                foreach (var o in new object[] { conv, scaler, frame, dec, f }) if (o != null) try { Marshal.ReleaseComObject(o); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        // a small copy for the Gallery (longest side = max), premultiplied BGRA so transparency draws right; null if unreadable
        public static System.Drawing.Bitmap Thumb(string path, int max) => Fit(path, max, max, out _);

        // the same, inside a box (never made bigger), and the picture's own size
        public static System.Drawing.Bitmap Fit(string path, int boxW, int boxH, out System.Drawing.Size full)
        {
            full = System.Drawing.Size.Empty;
            IWICImagingFactory f = null; IWICBitmapDecoder dec = null; IWICBitmapFrameDecode frame = null;
            IWICBitmapScaler scaler = null; IWICFormatConverter conv = null;
            try
            {
                f = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_WICImagingFactory));
                dec = f.CreateDecoderFromFilename(path, IntPtr.Zero, 0x80000000, 0);
                frame = dec.GetFrame(0);
                frame.GetSize(out uint w, out uint h);
                if (w == 0 || h == 0) return null;
                full = new System.Drawing.Size((int)w, (int)h);
                double k = Math.Min(1.0, Math.Min((double)boxW / w, (double)boxH / h));
                uint sw = Math.Max(1, (uint)Math.Round(w * k)), sh = Math.Max(1, (uint)Math.Round(h * k));
                IWICBitmapSource src = frame;
                if (sw != w || sh != h) { scaler = f.CreateBitmapScaler(); scaler.Initialize(frame, sw, sh, 3); src = scaler; }
                conv = f.CreateFormatConverter();
                var pbgra = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");   // GUID_WICPixelFormat32bppPBGRA
                conv.Initialize(src, ref pbgra, 0, IntPtr.Zero, 0, 0);
                uint stride = sw * 4;
                var px = new byte[stride * sh];
                conv.CopyPixels(IntPtr.Zero, stride, (uint)px.Length, px);
                var bmp = new System.Drawing.Bitmap((int)sw, (int)sh, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, (int)sw, (int)sh), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try { for (int y = 0; y < sh; y++) Marshal.Copy(px, (int)(y * stride), data.Scan0 + y * data.Stride, (int)stride); }
                finally { bmp.UnlockBits(data); }
                return bmp;
            }
            catch { return null; }
            finally
            {
                foreach (var o in new object[] { conv, scaler, frame, dec, f }) if (o != null) try { Marshal.ReleaseComObject(o); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        // "real" transparency: some pixels are actually see-through, not just an alpha channel that is all 255
        public static bool HasRealTransparency(byte[] bgra)
        {
            int n = bgra.Length / 4, clear = 0;
            for (int i = 3; i < bgra.Length; i += 4) if (bgra[i] < 250) clear++;
            return clear > 0 && clear >= Math.Max(1, n / 1000);   // at least 0.1% of the pixels
        }
    }

    // ---------------------------------------------------------------- WIC COM interfaces (vtable order matters)
    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWICImagingFactory
    {
        IWICBitmapDecoder CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string wzFilename, IntPtr pguidVendor, uint dwDesiredAccess, int metadataOptions);
        void CreateDecoderFromStream();
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder();
        void CreatePalette();
        IWICFormatConverter CreateFormatConverter();
        IWICBitmapScaler CreateBitmapScaler();
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWICBitmapDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        uint GetFrameCount();
        IWICBitmapFrameDecode GetFrame(uint index);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWICBitmapSource
    {
        void GetSize(out uint width, out uint height);
        void GetPixelFormat(out Guid format);
        void GetResolution(out double dpiX, out double dpiY);
        void CopyPalette(IntPtr palette);
        void CopyPixels(IntPtr rect, uint stride, uint bufferSize, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer);
    }

    [ComImport, Guid("3B16811B-6A43-4ec9-A813-3D930C13B940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWICBitmapFrameDecode : IWICBitmapSource
    {
        new void GetSize(out uint width, out uint height);
        new void GetPixelFormat(out Guid format);
        new void GetResolution(out double dpiX, out double dpiY);
        new void CopyPalette(IntPtr palette);
        new void CopyPixels(IntPtr rect, uint stride, uint bufferSize, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer);
        void GetMetadataQueryReader();
        void GetColorContexts();
        void GetThumbnail();
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWICFormatConverter : IWICBitmapSource
    {
        new void GetSize(out uint width, out uint height);
        new void GetPixelFormat(out Guid format);
        new void GetResolution(out double dpiX, out double dpiY);
        new void CopyPalette(IntPtr palette);
        new void CopyPixels(IntPtr rect, uint stride, uint bufferSize, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer);
        void Initialize(IWICBitmapSource source, ref Guid dstFormat, int dither, IntPtr palette, double alphaThresholdPercent, int paletteTranslate);
        void CanConvert();
    }

    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWICBitmapScaler : IWICBitmapSource
    {
        new void GetSize(out uint width, out uint height);
        new void GetPixelFormat(out Guid format);
        new void GetResolution(out double dpiX, out double dpiY);
        new void CopyPalette(IntPtr palette);
        new void CopyPixels(IntPtr rect, uint stride, uint bufferSize, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer);
        void Initialize(IWICBitmapSource source, uint width, uint height, int mode);
    }
}
