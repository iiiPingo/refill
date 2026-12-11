using System;
using System.IO;
using System.Text;

namespace Refill
{
    // What a file really is, from its first bytes: for files that came without an ending (a picture saved from a site
    // whose link had no .jpg, like HZOJvdqWAAENWyX). Only well-known signatures, so a wrong guess is very unlikely;
    // anything unclear gives null and the file is left as it is.
    static class Sniff
    {
        public static string FromFile(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[512];
                    int n = 0, r;
                    while (n < b.Length && (r = fs.Read(b, n, b.Length - n)) > 0) n += r;
                    return Ext(b, n);
                }
            }
            catch { return null; }
        }

        static bool At(byte[] b, int n, int off, string ascii)
        {
            if (off + ascii.Length > n) return false;
            for (int i = 0; i < ascii.Length; i++) if (b[off + i] != (byte)ascii[i]) return false;
            return true;
        }
        static bool At(byte[] b, int n, int off, params byte[] sig)
        {
            if (off + sig.Length > n) return false;
            for (int i = 0; i < sig.Length; i++) if (b[off + i] != sig[i]) return false;
            return true;
        }

        // the ending (".jpg") for the first n bytes, or null
        public static string Ext(byte[] b, int n)
        {
            if (b == null || n < 4) return null;
            if (At(b, n, 0, 0xFF, 0xD8, 0xFF)) return ".jpg";
            if (At(b, n, 0, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)) return ".png";
            if (At(b, n, 0, "GIF87a") || At(b, n, 0, "GIF89a")) return ".gif";
            if (At(b, n, 0, "RIFF") && n >= 12)
            {
                if (At(b, n, 8, "WEBP")) return ".webp";
                if (At(b, n, 8, "WAVE")) return ".wav";
                if (At(b, n, 8, "AVI ")) return ".avi";
                return null;
            }
            if (At(b, n, 4, "ftyp") && n >= 12)
            {
                string brand = Encoding.ASCII.GetString(b, 8, 4);
                switch (brand)
                {
                    case "avif": case "avis": return ".avif";
                    case "heic": case "heix": case "heim": case "heis": case "mif1": case "msf1": return ".heic";
                    case "M4A ": case "M4B ": return ".m4a";
                    case "qt  ": return ".mov";
                    case "3gp4": case "3gp5": case "3gp6": case "3g2a": return ".3gp";
                    default: return ".mp4";   // isom, mp41, mp42, avc1, dash, M4V...
                }
            }
            if (At(b, n, 0, 0x1A, 0x45, 0xDF, 0xA3)) return Contains(b, n, "webm") ? ".webm" : ".mkv";
            if (At(b, n, 0, "%PDF-")) return ".pdf";
            if (At(b, n, 0, 0x50, 0x4B, 3, 4)) return At(b, n, 30, "mimetypeapplication/epub+zip") ? ".epub" : ".zip";
            if (At(b, n, 0, 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C)) return ".7z";
            if (At(b, n, 0, 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07)) return ".rar";
            if (At(b, n, 0, 0x1F, 0x8B, 0x08)) return ".gz";
            if (At(b, n, 0, "OggS")) return ".ogg";
            if (At(b, n, 0, "fLaC")) return ".flac";
            if (At(b, n, 0, "ID3")) return ".mp3";
            if (n >= 2 && b[0] == 0xFF && (b[1] == 0xFB || b[1] == 0xF3 || b[1] == 0xF2)) return ".mp3";
            if (At(b, n, 0, 0x49, 0x49, 0x2A, 0) || At(b, n, 0, 0x4D, 0x4D, 0, 42)) return ".tif";
            if (At(b, n, 0, 0, 0, 1, 0) && n >= 6 && b[4] > 0 && b[5] == 0) return ".ico";
            if (At(b, n, 0, "BM") && n >= 14 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0) return ".bmp";
            if (At(b, n, 0, "MZ")) return ".exe";
            if (At(b, n, 0, "{\\rtf")) return ".rtf";
            if (LooksLikeSvg(b, n)) return ".svg";
            return null;
        }

        static bool Contains(byte[] b, int n, string ascii) => Encoding.ASCII.GetString(b, 0, n).IndexOf(ascii, StringComparison.Ordinal) >= 0;

        static bool LooksLikeSvg(byte[] b, int n)
        {
            string t = Encoding.UTF8.GetString(b, 0, n).TrimStart('﻿', ' ', '\t', '\r', '\n');
            if (!t.StartsWith("<")) return false;
            return t.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // a web server's Content-Type, for a download that the bytes can't name
        public static string FromMime(string mime)
        {
            string m = (mime ?? "").Split(';')[0].Trim().ToLowerInvariant();
            switch (m)
            {
                case "image/jpeg": case "image/jpg": case "image/pjpeg": return ".jpg";
                case "image/png": return ".png";
                case "image/gif": return ".gif";
                case "image/webp": return ".webp";
                case "image/avif": return ".avif";
                case "image/heic": return ".heic";
                case "image/svg+xml": return ".svg";
                case "image/bmp": return ".bmp";
                case "image/x-icon": case "image/vnd.microsoft.icon": return ".ico";
                case "video/mp4": return ".mp4";
                case "video/webm": return ".webm";
                case "video/x-matroska": return ".mkv";
                case "video/quicktime": return ".mov";
                case "audio/mpeg": return ".mp3";
                case "audio/ogg": return ".ogg";
                case "audio/flac": return ".flac";
                case "audio/wav": case "audio/x-wav": return ".wav";
                case "audio/mp4": return ".m4a";
                case "application/pdf": return ".pdf";
                case "application/zip": case "application/x-zip-compressed": return ".zip";
                case "application/x-7z-compressed": return ".7z";
                case "application/vnd.rar": case "application/x-rar-compressed": return ".rar";
                case "application/epub+zip": return ".epub";
                case "text/plain": return ".txt";
                case "text/csv": return ".csv";
                default: return null;
            }
        }

        // a name with no ending gets one; null = nothing to add (it has an ending, or the bytes don't say)
        public static string NameWithEnding(string path)
        {
            string name = Path.GetFileName(path) ?? "";
            if (name.Length == 0 || Path.GetExtension(name).Length > 1 && Classifier.ByExtension(name) != null) return null;
            if (Path.GetExtension(name).Length > 1 && !LooksRandom(Path.GetExtension(name))) return null;
            string ext = FromFile(path);
            return ext == null ? null : name + ext;
        }

        // ".1a2b3c" style "endings" from a link's id are not real ones; a real ending is short letters/digits we know of
        static bool LooksRandom(string ext) => ext.Length > 6 || ext.IndexOf(' ') >= 0;
    }
}
