using System.Collections.Generic;
using System.Linq;

namespace Refill
{
    // One-tap jobs: "make this small enough for Discord" rather than codecs and bitrates.
    sealed class Preset
    {
        public string Id, Name, Hint, To, Suffix;
        public Family For;
        public Eng Engine;
        public int TargetMB;     // size presets: aim under this many MB
        public int MaxHeight;    // 0 = keep
        public int Quality;      // video CRF, or JPEG quality for pictures
        public string Pdf;       // Ghostscript PDFSETTINGS
    }

    static class Presets
    {
        public static readonly List<Preset> All = new List<Preset>
        {
            new Preset { Id = "small", Name = "Smaller", Hint = "Same video, much smaller file. Up to 1080p.", For = Family.Video, To = "mp4", Engine = Eng.Ffmpeg, Quality = 28, MaxHeight = 1080, Suffix = " (small)" },
            new Preset { Id = "discord", Name = "Discord", Hint = "Under 10 MB so it uploads without Nitro.", For = Family.Video, To = "mp4", Engine = Eng.Ffmpeg, TargetMB = 10, MaxHeight = 720, Suffix = " (Discord)" },
            new Preset { Id = "whatsapp", Name = "WhatsApp", Hint = "Under 16 MB, plays on any phone.", For = Family.Video, To = "mp4", Engine = Eng.Ffmpeg, TargetMB = 16, MaxHeight = 720, Suffix = " (WhatsApp)" },
            new Preset { Id = "email", Name = "Email", Hint = "Under 25 MB, the usual attachment limit.", For = Family.Video, To = "mp4", Engine = Eng.Ffmpeg, TargetMB = 25, MaxHeight = 1080, Suffix = " (email)" },
            new Preset { Id = "audio", Name = "Audio only", Hint = "Keeps the sound as an MP3.", For = Family.Video, To = "mp3", Engine = Eng.Ffmpeg, Suffix = "" },
            new Preset { Id = "gif", Name = "GIF", Hint = "A short looping GIF, 480 wide.", For = Family.Video, To = "gif", Engine = Eng.Ffmpeg, Suffix = "" },
            new Preset { Id = "asmall", Name = "Smaller", Hint = "MP3 at 128 kbps.", For = Family.Audio, To = "mp3", Engine = Eng.Ffmpeg, Suffix = " (small)" },
            new Preset { Id = "jpg", Name = "JPG for anywhere", Hint = "Phone photos (HEIC) and WebP become JPG that opens on any device.", For = Family.Image, To = "jpg", Engine = Eng.BuiltIn, Quality = 90, Suffix = "" },
            new Preset { Id = "imgpdf", Name = "PDF", Hint = "Each picture or scan as a PDF page, ready to send.", For = Family.Image, To = "pdf", Engine = Eng.BuiltIn, Suffix = "" },
            new Preset { Id = "mp3", Name = "MP3", Hint = "Plays everywhere, at 192 kbps.", For = Family.Audio, To = "mp3", Engine = Eng.Ffmpeg, Suffix = "" },
            new Preset { Id = "imgsmall", Name = "Smaller", Hint = "JPG at good quality, up to 2560 px.", For = Family.Image, To = "jpg", Engine = Eng.BuiltIn, Quality = 82, MaxHeight = 2560, Suffix = " (small)" },
            new Preset { Id = "pdfsmall", Name = "Compress", Hint = "Smaller PDF for sharing. Pictures get lighter.", For = Family.Pdf, To = "pdf", Engine = Eng.Gs, Pdf = "/ebook", Suffix = " (small)" },
            new Preset { Id = "pdfprint", Name = "Print quality", Hint = "Smaller, but still sharp on paper.", For = Family.Pdf, To = "pdf", Engine = Eng.Gs, Pdf = "/printer", Suffix = " (print)" },
        };

        // the plain "make it smaller" choice for a kind of file (right-click Compress…), or null
        public static Preset Smaller(string ext) => For(ext).FirstOrDefault(p => p.Id == "small" || p.Id == "asmall" || p.Id == "imgsmall" || p.Id == "pdfsmall");

        public static Preset Get(string id) => All.FirstOrDefault(p => p.Id == id);
        public static List<Preset> For(string ext)
        {
            var f = Formats.FamilyOf(ext);
            return All.Where(p => p.For == f && !(ext == "gif" && p.Id == "gif") && !(p.Suffix == "" && Formats.Same(ext, p.To))).ToList();   // no "JPG" for a JPG
        }

        // single-pass bitrate that lands a video under a size: what's left after the sound, with 5% kept back for the container
        public static int VideoKbps(Preset p, double seconds, int audioKbps = 96)
        {
            if (p.TargetMB <= 0 || seconds <= 0) return 0;
            double total = p.TargetMB * 8.0 * 1024 * 1024 * 0.95 / seconds / 1000.0;
            // a long video: give the picture what is left, down to very low, rather than quietly going over the size
            // (and a clip of a few frames must not ask for more than x264 can count: 100 Mbps is far past any need)
            return (int)System.Math.Max(40, System.Math.Min(100000, total - (total < audioKbps + 100 ? 48 : audioKbps)));
        }
    }
}
