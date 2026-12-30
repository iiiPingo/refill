using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace Refill
{
    // Pictures in and out without any engine: GDI+ for the usual formats, Windows' own WIC codecs for HEIC, WebP and AVIF
    // (when the PC has those extensions). Phone photos are turned upright from their EXIF orientation.
    static class ImageIo
    {
        static readonly bool Mono = Type.GetType("Mono.Runtime") != null;

        public static Bitmap Load(string path)
        {
            string ext = Formats.Ext(path);
            Bitmap bmp = null;
            if (ext != "heic" && ext != "heif" && ext != "webp" && ext != "avif")
            {
                try
                {
                    using (var fs = File.OpenRead(path))
                    using (var img = Image.FromStream(fs, false, false))
                    {
                        if (ImageProbe.TooBig(img.Width, img.Height)) throw TooBig(img.Width, img.Height);
                        bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                        if (img.HorizontalResolution > 0 && img.VerticalResolution > 0) bmp.SetResolution(img.HorizontalResolution, img.VerticalResolution);
                        using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);
                        Upright(bmp, img);
                        return bmp;
                    }
                }
                catch (Exception ex) when (!(ex is ConvertError)) { bmp?.Dispose(); bmp = null; if (Mono) throw new ConvertError("Couldn't read this picture: " + ex.Message); }
            }
            var size = Mono ? Size.Empty : ImageProbe.Size(path);
            if (ImageProbe.TooBig(size.Width, size.Height)) throw TooBig(size.Width, size.Height);
            bmp = Mono ? null : ImageProbe.Thumb(path, int.MaxValue);   // WIC, full size (Mono, the Linux test runner, has no WIC)
            if (bmp == null) throw new ConvertError(ext == "heic" || ext == "heif"
                ? "Windows couldn't read this HEIC photo. Install the HEIF extension from the Microsoft Store, or the Images pack in Refill."
                : "Couldn't read this picture.");
            return bmp;
        }

        static ConvertError TooBig(int w, int h) => new ConvertError("This picture is too big to open: " + w + " × " + h + ".");

        static void Upright(Bitmap bmp, Image src)
        {
            try
            {
                if (!src.PropertyIdList.Contains(0x0112)) return;
                int o = src.GetPropertyItem(0x0112).Value[0];
                var r = o == 3 ? RotateFlipType.Rotate180FlipNone : o == 6 ? RotateFlipType.Rotate90FlipNone : o == 8 ? RotateFlipType.Rotate270FlipNone
                      : o == 2 ? RotateFlipType.RotateNoneFlipX : o == 4 ? RotateFlipType.RotateNoneFlipY : o == 5 ? RotateFlipType.Rotate90FlipX
                      : o == 7 ? RotateFlipType.Rotate270FlipX : RotateFlipType.RotateNoneFlipNone;
                if (r != RotateFlipType.RotateNoneFlipNone) bmp.RotateFlip(r);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // a copy no larger than max on its longest side (the same bitmap object when it already fits)
        public static Bitmap Fit(Bitmap src, int max)
        {
            if (max <= 0 || Math.Max(src.Width, src.Height) <= max) return src;
            double k = (double)max / Math.Max(src.Width, src.Height);
            int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
            var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var wrap = new ImageAttributes()) { wrap.SetWrapMode(WrapMode.TileFlipXY); g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap); }
            }
            return dst;
        }

        // JPG has no see-through pixels: they go white instead of black
        public static Bitmap OnWhite(Bitmap src)
        {
            var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dst)) { g.Clear(Color.White); g.DrawImage(src, 0, 0, src.Width, src.Height); }
            return dst;
        }

        public static void Save(Bitmap bmp, string path, int quality = 90)
        {
            string ext = Formats.Ext(path);
            switch (ext)
            {
                case "jpg": case "jpeg": case "jfif":
                    using (var flat = OnWhite(bmp)) SaveJpeg(flat, path, quality);
                    return;
                case "png": bmp.Save(path, ImageFormat.Png); return;
                case "bmp": using (var flat = OnWhite(bmp)) flat.Save(path, ImageFormat.Bmp); return;
                case "gif": bmp.Save(path, ImageFormat.Gif); return;
                case "tif": case "tiff": bmp.Save(path, ImageFormat.Tiff); return;
                case "ico": SaveIco(bmp, path); return;
            }
            throw new ConvertError("Refill can't write ." + ext + " pictures by itself.");
        }

        public static void SaveJpeg(Image img, string path, int quality)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var p = new EncoderParameters(1))
            {
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(1, Math.Min(100, quality)));
                img.Save(path, codec, p);
            }
        }

        public static byte[] JpegBytes(Image img, int quality)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var ms = new MemoryStream())
            using (var p = new EncoderParameters(1))
            {
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                img.Save(ms, codec, p);
                return ms.ToArray();
            }
        }

        // a Windows icon with 16 to 256 px sizes, each stored as PNG (what Windows Vista and later read)
        static void SaveIco(Bitmap src, string path)
        {
            int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
            var pngs = sizes.Select(s =>
            {
                using (var sq = new Bitmap(s, s, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(sq))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        double k = (double)s / Math.Max(src.Width, src.Height);
                        int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
                        g.DrawImage(src, (s - w) / 2, (s - h) / 2, w, h);
                    }
                    using (var ms = new MemoryStream()) { sq.Save(ms, ImageFormat.Png); return ms.ToArray(); }
                }
            }).ToArray();
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }

    // a conversion failure worth showing to him as it is (plain words, no stack trace)
    sealed class ConvertError : Exception { public ConvertError(string msg) : base(msg) { } }
}
