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

        // How a phone held sideways says its photo must be turned (EXIF orientation, 1 to 8): only the start of a JPG is read.
        static int Orientation(string path)
        {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".jpg" && ext != ".jpeg" && ext != ".jfif") return 1;
            try
            {
                using (var f = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                {
                    if (f.ReadByte() != 0xFF || f.ReadByte() != 0xD8) return 1;
                    for (int seg = 0; seg < 20; seg++)
                    {
                        if (f.ReadByte() != 0xFF) return 1;
                        int mark; while ((mark = f.ReadByte()) == 0xFF) { }
                        if (mark < 0 || mark == 0xDA || mark == 0xD9) return 1;
                        int len = ((f.ReadByte() << 8) | f.ReadByte()) - 2; if (len < 0) return 1;
                        if (mark != 0xE1) { f.Seek(len, System.IO.SeekOrigin.Current); continue; }
                        var b = new byte[len]; int got = 0, n;
                        while (got < len && (n = f.Read(b, got, len - got)) > 0) got += n;
                        if (got < 20 || b[0] != 'E' || b[1] != 'x' || b[2] != 'i' || b[3] != 'f') continue;
                        bool little = b[6] == 'I';
                        int U16(int at) => at + 2 > got ? 0 : little ? b[at] | b[at + 1] << 8 : b[at] << 8 | b[at + 1];
                        int U32(int at) => little ? U16(at) | U16(at + 2) << 16 : U16(at) << 16 | U16(at + 2);
                        int dir = 6 + U32(10); if (dir < 6 || dir > got - 2) return 1;
                        for (int i = 0, count = U16(dir); i < count; i++) { int at = dir + 2 + i * 12; if (at + 12 > got) return 1; if (U16(at) == 0x0112) { int o = U16(at + 8); return o >= 1 && o <= 8 ? o : 1; } }
                        return 1;
                    }
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return 1;
        }
        static readonly System.Drawing.RotateFlipType[] Turns = { 0, 0, System.Drawing.RotateFlipType.RotateNoneFlipX, System.Drawing.RotateFlipType.Rotate180FlipNone, System.Drawing.RotateFlipType.RotateNoneFlipY,
            System.Drawing.RotateFlipType.Rotate90FlipX, System.Drawing.RotateFlipType.Rotate90FlipNone, System.Drawing.RotateFlipType.Rotate270FlipX, System.Drawing.RotateFlipType.Rotate270FlipNone };

        // more dots than this take over a gigabyte of memory: a small file can say it holds that many
        public const long MostDots = 250_000_000;
        public static bool TooBig(long w, long h) => w * h > MostDots;

        // how big a picture is, from its first bytes: nothing is unpacked. Empty when it can't be told
        public static System.Drawing.Size Size(string path)
        {
            IWICImagingFactory f = null; IWICBitmapDecoder dec = null; IWICBitmapFrameDecode frame = null;
            try
            {
                f = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_WICImagingFactory));
                dec = f.CreateDecoderFromFilename(path, IntPtr.Zero, 0x80000000, 0);
                frame = dec.GetFrame(0);
                frame.GetSize(out uint w, out uint h);
                return Orientation(path) > 4 ? new System.Drawing.Size((int)h, (int)w) : new System.Drawing.Size((int)w, (int)h);
            }
            catch { return System.Drawing.Size.Empty; }
            finally { foreach (var o in new object[] { frame, dec, f }) if (o != null) try { Marshal.ReleaseComObject(o); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // the same, inside a box (never made bigger), upright, and the picture's own size
        public static System.Drawing.Bitmap Fit(string path, int boxW, int boxH, out System.Drawing.Size full)
        {
            full = System.Drawing.Size.Empty;
            int turn = Orientation(path); if (turn > 4) { int side = boxW; boxW = boxH; boxH = side; }
            IWICImagingFactory f = null; IWICBitmapDecoder dec = null; IWICBitmapFrameDecode frame = null;
            IWICBitmapScaler scaler = null; IWICFormatConverter conv = null;
            try
            {
                f = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_WICImagingFactory));
                dec = f.CreateDecoderFromFilename(path, IntPtr.Zero, 0x80000000, 0);
                frame = dec.GetFrame(0);
                frame.GetSize(out uint w, out uint h);
                if (w == 0 || h == 0) return null;
                full = turn > 4 ? new System.Drawing.Size((int)h, (int)w) : new System.Drawing.Size((int)w, (int)h);
                double k = Math.Min(1.0, Math.Min((double)boxW / w, (double)boxH / h));
                uint sw = Math.Max(1, (uint)Math.Round(w * k)), sh = Math.Max(1, (uint)Math.Round(h * k));
                if (TooBig(sw, sh)) return null;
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
                if (turn > 1) bmp.RotateFlip(Turns[turn]);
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
